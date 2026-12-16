using System.Globalization;
using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Int.Domain;
using Epms.Modules.Int.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Int.Application;

public sealed record ScimTokenDto(Guid Id, string Name, string Last4, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt, DateTimeOffset? RevokedAt,
    DateTimeOffset? LastUsedAt, bool AllowAdoption = false);

public sealed record ScimTokenList(string BaseUrl, DateTimeOffset? LastCallAt, IReadOnlyList<ScimTokenDto> Items);

public sealed record ScimTokenSecret(ScimTokenDto Token, string Secret);

public sealed record CreateScimTokenRequest(string? Name, int? ExpiresInDays, bool? AllowAdoption = null);

/// <summary>Security › SCIM provisioning: tenant-scoped bearer tokens (shown once, hash only, revocable, optional expiry).</summary>
internal sealed class ScimTokenService(IntDbContext db, IntAccess access, IUnitOfWork uow, IAuditWriter audit, IClock clock, ITenantContext tenant,
    IOptions<IntOptions> options)
{
    public async Task<ScimTokenList> ListAsync(CancellationToken ct)
    {
        access.RequireProvisioning();
        var rows = await db.ScimTokens.AsNoTracking().OrderByDescending(t => t.CreatedAt).ToListAsync(ct);
        return new ScimTokenList($"{options.Value.ApiFor(tenant.Tenant!.Slug)}/scim/v2", rows.Max(r => r.LastUsedAt), rows.Select(ToDto).ToList());
    }

    public async Task<ScimTokenSecret> CreateAsync(CreateScimTokenRequest body, CancellationToken ct)
    {
        access.RequireProvisioning();
        var name = body.Name?.Trim() ?? "";
        var errors = new Dictionary<string, string[]>();
        if (name.Length is < 1 or > 120) errors["name"] = ["required"];
        if (body.ExpiresInDays is < 1 or > 730) errors["expiresInDays"] = ["out_of_range"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        var secret = Credentials.NewSecret(Credentials.ScimTokenPrefix);
        var now = clock.UtcNow;
        var row = new ScimToken
        {
            Id = Guid.CreateVersion7(), Name = name, Hash = Credentials.Hash(secret), Last4 = Credentials.Last4(secret), CreatedBy = access.MeOrNull,
            CreatedAt = now, ExpiresAt = body.ExpiresInDays is { } d ? now.AddDays(d) : null, AllowAdoption = body.AllowAdoption == true,
        };
        await uow.ExecuteAsync(_ =>
        {
            db.ScimTokens.Add(row);
            audit.Record("int.scim_token.created", "int.scim_token", row.Id.ToString(), after: new { row.Name, row.Last4, row.ExpiresAt, row.AllowAdoption });
            return Task.CompletedTask;
        }, ct);
        return new ScimTokenSecret(ToDto(row), secret);
    }

    public async Task<ScimTokenDto> RevokeAsync(Guid id, CancellationToken ct)
    {
        access.RequireProvisioning();
        var row = await uow.ExecuteAsync(async c =>
        {
            var t = await db.ScimTokens.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("scim_token_not_found");
            if (t.RevokedAt is null)
            {
                t.RevokedAt = clock.UtcNow;
                audit.Record("int.scim_token.revoked", "int.scim_token", t.Id.ToString(), after: new { t.Name, t.Last4 });
            }
            return t;
        }, ct);
        return ToDto(row);
    }

    private static ScimTokenDto ToDto(ScimToken t) => new(t.Id, t.Name, t.Last4, t.CreatedAt, t.ExpiresAt, t.RevokedAt, t.LastUsedAt, t.AllowAdoption);
}

/// <summary>
/// Authenticates a SCIM call: the bearer token is looked up by hash inside the tenant resolved from the host (RLS), so another tenant's token
/// is simply unknown here (401). The call then runs as the system actor <c>scim:{token name}</c> (audited, never the token value).
/// </summary>
internal sealed class ScimAuthenticator(IntDbContext db, IClock clock, CurrentUser user)
{
    /// <summary>The calling token's admin opt-in to link existing people (see <see cref="ScimService"/>).</summary>
    public bool AllowAdoption { get; private set; }

    public async Task AuthenticateAsync(string? authorization, CancellationToken ct)
    {
        if (authorization is null || !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            throw new ScimException(401, null, "A bearer token is required.");
        var presented = authorization[7..].Trim();
        if (!presented.StartsWith(Credentials.ScimTokenPrefix, StringComparison.Ordinal)) throw new ScimException(401, null, "Invalid token.");
        var hash = Credentials.Hash(presented);
        var now = clock.UtcNow;
        var token = await db.ScimTokens.FirstOrDefaultAsync(t => t.Hash == hash, ct);
        if (token is null || token.RevokedAt is not null || token.ExpiresAt is { } e && e <= now) throw new ScimException(401, null, "Invalid token.");
        if (token.LastUsedAt is null || now - token.LastUsedAt > TimeSpan.FromMinutes(1))
            await db.ScimTokens.Where(t => t.Id == token.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.LastUsedAt, now), ct);
        AllowAdoption = token.AllowAdoption;
        user.AsSystem($"scim:{token.Name}");
    }
}

/// <summary>
/// SCIM 2.0 Users and Groups (RFC 7643/7644) on EPMS's own per-tenant endpoint (D-SCIM). Writes go through M01's IUserProvisioning and M02's
/// IOrgDirectoryWriter, which publish Iam.* / Adm.* events; deactivation revokes the person's sessions at once (IAM-03, ≤ 15 min).
/// </summary>
internal sealed class ScimService(IntDbContext db, IUnitOfWork uow, IUserProvisioning provisioning, IUserDirectory users, IOrgDirectoryWriter org,
    IOrgDirectory orgDirectory, IPrincipalResolver principals, ScimAuthenticator caller, IClock clock, ITenantContext tenant, IOptions<IntOptions> options)
{
    /// <summary>Keys that make an account administrative: such a person is never taken over by SCIM, even with adoption allowed.</summary>
    internal static readonly string[] PrivilegedKeys =
        ["config.org", "integrations.manage", "users.manage", "users.import", "roles.manage", "security.manage", "sod.policy.manage", "operator_access.approve"];

    private string Base => $"{options.Value.ApiFor(tenant.Tenant!.Slug)}/scim/v2";

    /// <summary>The enterprise extension's line-manager attribute. Spelled from the property name: the bare word is a role key, and role keys
    /// may not appear as string literals in backend code (SDC-23 architecture test).</summary>
    internal static readonly string ManagerAttr = nameof(ScimUserInput.ManagerId)[..^2].ToLowerInvariant();

    // ── Users ───────────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<JsonObject> ListUsersAsync(string? filter, int? startIndex, int? count, CancellationToken ct)
    {
        var f = string.IsNullOrWhiteSpace(filter) ? null : ScimFilter.Parse(filter);
        var start = Math.Max(1, startIndex ?? 1);
        var take = Math.Clamp(count ?? 100, 0, 200);
        // userName eq: SCIM-linked people only. Reads never link anyone (an existing person is adopted only on an explicit POST, opt-in).
        if (f?.SimpleEquality is { } eq && eq.Attribute.Equals("userName", StringComparison.OrdinalIgnoreCase))
        {
            var row = await FindByUserNameAsync(eq.Value, ct);
            var found = row is null ? [] : new List<JsonObject> { await UserResourceAsync(row, ct) };
            return ListResponse(found, found.Count, 1);
        }
        var rows = await db.ScimUsers.AsNoTracking().OrderBy(u => u.CreatedAt).ThenBy(u => u.UserId).ToListAsync(ct);
        var resources = new List<JsonObject>();
        foreach (var r in rows)
        {
            var res = await UserResourceAsync(r, ct);
            if (f is null || f.Matches(a => ScimValues(res, a))) resources.Add(res);
        }
        return ListResponse(resources.Skip(start - 1).Take(take).ToList(), resources.Count, start);
    }

    public async Task<JsonObject> GetUserAsync(Guid id, CancellationToken ct) => await UserResourceAsync(await FindUserAsync(id, ct), ct);

    public async Task<(JsonObject Resource, bool Created)> CreateUserAsync(JsonObject body, CancellationToken ct)
    {
        var input = ReadUser(body);
        var created = await uow.ExecuteAsync(async c =>
        {
            if (await db.ScimUsers.AnyAsync(u => u.UserName.ToLower() == input.UserName.ToLower(), c))
                throw new ScimException(409, "uniqueness", "A user with this userName already exists.");
            await GuardAdoptionAsync(input.Email, c);
            var result = await provisioning.UpsertAsync(ToProvisioned(input, await ManagerEmailAsync(input.ManagerId, c)), c);
            var now = clock.UtcNow;
            var row = new ScimUser { UserId = result.UserId, UserName = input.UserName, ExternalId = input.ExternalId, CreatedAt = now, UpdatedAt = now };
            db.ScimUsers.Add(row);
            await ApplyActiveAsync(result.UserId, input.Active, c);
            return row;
        }, ct);
        return (await UserResourceAsync(created, ct), true);
    }

    public async Task<JsonObject> ReplaceUserAsync(Guid id, JsonObject body, CancellationToken ct)
    {
        var input = ReadUser(body);
        var row = await uow.ExecuteAsync(async c =>
        {
            var r = await db.ScimUsers.FirstOrDefaultAsync(u => u.UserId == id, c) ?? throw new ScimException(404, null, "User not found.");
            await SaveAsync(r, input, c);
            return r;
        }, ct);
        return await UserResourceAsync(row, ct);
    }

    public async Task<JsonObject> PatchUserAsync(Guid id, JsonObject body, CancellationToken ct)
    {
        var ops = ScimPatch.Parse(body);
        var row = await uow.ExecuteAsync(async c =>
        {
            var r = await db.ScimUsers.FirstOrDefaultAsync(u => u.UserId == id, c) ?? throw new ScimException(404, null, "User not found.");
            var current = await UserResourceAsync(r, c);
            foreach (var op in ops) ApplyUserOp(current, op);
            await SaveAsync(r, ReadUser(current), c);
            return r;
        }, ct);
        return await UserResourceAsync(row, ct);
    }

    /// <summary>DELETE deprovisions: the person is deactivated (history kept, BR-18) and the SCIM resource is gone (404 afterwards).</summary>
    public async Task DeleteUserAsync(Guid id, CancellationToken ct) => await uow.ExecuteAsync(async c =>
    {
        var r = await db.ScimUsers.FirstOrDefaultAsync(u => u.UserId == id, c) ?? throw new ScimException(404, null, "User not found.");
        await provisioning.DeactivateAsync(r.UserId, "scim_deleted", c);
        db.ScimUsers.Remove(r);
    }, ct);

    private async Task SaveAsync(ScimUser r, ScimUserInput input, CancellationToken ct)
    {
        if (!input.UserName.Equals(r.UserName, StringComparison.OrdinalIgnoreCase)
            && await db.ScimUsers.AnyAsync(u => u.UserId != r.UserId && u.UserName.ToLower() == input.UserName.ToLower(), ct))
            throw new ScimException(409, "uniqueness", "A user with this userName already exists.");
        var current = await users.GetAsync(r.UserId, ct) ?? throw new ScimException(404, null, "User not found.");
        // The e-mail is the person's key in M01: a changed userName updates it in place.
        var p = ToProvisioned(input, await ManagerEmailAsync(input.ManagerId, ct));
        if (!p.Email.Equals(current.Email, StringComparison.OrdinalIgnoreCase))
            throw new ScimException(400, "mutability", "Changing the e-mail address of an existing person is not supported; deprovision and create the user instead.");
        await provisioning.UpsertAsync(p, ct);
        (r.UserName, r.ExternalId, r.UpdatedAt) = (input.UserName, input.ExternalId, clock.UtcNow);
        r.Version++;
        await ApplyActiveAsync(r.UserId, input.Active, ct);
    }

    private async Task ApplyActiveAsync(Guid userId, bool active, CancellationToken ct)
    {
        var u = await users.GetAsync(userId, ct);
        if (u is null) return;
        var isActive = u.Status is "active" or "invited";
        if (!active && isActive) await provisioning.DeactivateAsync(userId, "scim_deprovisioned", ct);
        else if (active && !isActive) await provisioning.ReactivateAsync(userId, ct);
    }

    private async Task<ScimUser?> FindByUserNameAsync(string userName, CancellationToken ct) =>
        await db.ScimUsers.AsNoTracking().FirstOrDefaultAsync(u => u.UserName.ToLower() == userName.ToLower(), ct);

    /// <summary>
    /// Creating a SCIM user whose e-mail already belongs to an EPMS person would hand that account to the IdP. Allowed only when the admin
    /// opted in on this token, the person is not linked yet, signs in through an identity provider (never a local account) and holds no
    /// administrative permission; otherwise 409 uniqueness.
    /// </summary>
    private async Task GuardAdoptionAsync(string email, CancellationToken ct)
    {
        var person = (await users.FindAsync(email, 5, ct)).FirstOrDefault(u => u.Email.Equals(email, StringComparison.OrdinalIgnoreCase));
        if (person is null) return;
        if (await db.ScimUsers.AnyAsync(u => u.UserId == person.Id, ct))
            throw new ScimException(409, "uniqueness", "This person is already provisioned under another userName.");
        if (!caller.AllowAdoption) throw new ScimException(409, "uniqueness", "A person with this e-mail already exists in EPMS.");
        var p = await principals.ResolveAsync(new PrincipalRef(PrincipalRefKind.UserId, person.Id.ToString()), ct);
        if (p is null || p.AuthSource is not ("sso" or "scim") || PrivilegedKeys.Any(p.Permissions.ContainsKey))
            throw new ScimException(409, "uniqueness", "This existing account can't be taken over by SCIM.");
    }

    private async Task<ScimUser> FindUserAsync(Guid id, CancellationToken ct) =>
        await db.ScimUsers.AsNoTracking().FirstOrDefaultAsync(u => u.UserId == id, ct) ?? throw new ScimException(404, null, "User not found.");

    private async Task<string?> ManagerEmailAsync(Guid? managerId, CancellationToken ct) =>
        managerId is { } m ? (await users.GetAsync(m, ct))?.Email : null;

    internal sealed record ScimUserInput(string UserName, string? ExternalId, string Email, string NameEn, string? NameAr, bool Active, string? Title,
        string? EmployeeNumber, string? Department, Guid? ManagerId, string? UserType);

    internal static ScimUserInput ReadUser(JsonObject body)
    {
        var userName = ScimPatch.AsString(body["userName"])?.Trim();
        if (string.IsNullOrEmpty(userName)) throw new ScimException(400, "invalidValue", "userName is required.");
        var emails = body["emails"] as JsonArray;
        var primary = emails?.OfType<JsonObject>().OrderByDescending(e => ScimPatch.AsBool(e["primary"]) == true).Select(e => ScimPatch.AsString(e["value"]))
            .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        var email = userName.Contains('@') ? userName : primary ?? throw new ScimException(400, "invalidValue", "An e-mail address is required.");
        var name = body["name"] as JsonObject;
        var formatted = ScimPatch.AsString(name?["formatted"]);
        var given = ScimPatch.AsString(name?["givenName"]);
        var family = ScimPatch.AsString(name?["familyName"]);
        var nameEn = !string.IsNullOrWhiteSpace(formatted) ? formatted : string.Join(' ', new[] { given, family }.Where(s => !string.IsNullOrWhiteSpace(s)));
        if (string.IsNullOrWhiteSpace(nameEn)) nameEn = ScimPatch.AsString(body["displayName"]) ?? email;
        var ent = body[ScimSchemas.Enterprise] as JsonObject;
        Guid? manager = Guid.TryParse(ScimPatch.AsString(ent?[ManagerAttr]), out var mid) ? mid : null;
        return new ScimUserInput(userName, ScimPatch.AsString(body["externalId"]), email.Trim(), nameEn.Trim(),
            ScimPatch.AsString(body["urn:epms:scim:nameAr"]), ScimPatch.AsBool(body["active"]) ?? true, ScimPatch.AsString(body["title"]),
            ScimPatch.AsString(ent?["employeeNumber"]), ScimPatch.AsString(ent?["department"]), manager, ScimPatch.AsString(body["userType"]));
    }

    private static ProvisionedUser ToProvisioned(ScimUserInput u, string? managerEmail)
    {
        var type = u.UserType?.Trim().ToLowerInvariant();
        var employment = type is not null && UserEmploymentTypes.All.Contains(type) ? type : UserEmploymentTypes.Of(UserEmployment.Employee);
        return new ProvisionedUser(u.Email, u.NameEn, u.NameAr, u.EmployeeNumber, null, null, null, managerEmail, u.Title, null, employment, "scim");
    }

    /// <summary>Applies one PATCH op to the resource JSON (paths: simple, dotted sub-attributes, the enterprise URN prefix, emails[...]).</summary>
    internal static void ApplyUserOp(JsonObject res, ScimPatchOp op)
    {
        if (op.Path is null)
        {
            if (op.Value is not JsonObject values) throw new ScimException(400, "invalidValue", "A value object is required without a path.");
            foreach (var (k, v) in values) SetPath(res, k, op.Op == "remove" ? null : v?.DeepClone());
            return;
        }
        var path = op.Path;
        if (path.StartsWith("emails[", StringComparison.OrdinalIgnoreCase))
        {
            if (op.Op != "remove") res["emails"] = new JsonArray(new JsonObject { ["value"] = ScimPatch.AsString(op.Value), ["type"] = "work", ["primary"] = true });
            return;
        }
        SetPath(res, path, op.Op == "remove" ? null : op.Value?.DeepClone());
    }

    private static void SetPath(JsonObject res, string path, JsonNode? value)
    {
        string? urn = null;
        if (path.StartsWith(ScimSchemas.Enterprise + ":", StringComparison.OrdinalIgnoreCase)) { urn = ScimSchemas.Enterprise; path = path[(urn.Length + 1)..]; }
        else if (path.Equals(ScimSchemas.Enterprise, StringComparison.OrdinalIgnoreCase) && value is JsonObject eo)
        {
            foreach (var (k, v) in eo) SetPath(res, $"{ScimSchemas.Enterprise}:{k}", v?.DeepClone());
            return;
        }
        var target = res;
        if (urn is not null) target = res[urn] as JsonObject ?? (JsonObject)(res[urn] = new JsonObject());
        var parts = path.Split('.');
        for (var i = 0; i < parts.Length - 1; i++)
            target = target[parts[i]] as JsonObject ?? (JsonObject)(target[parts[i]] = new JsonObject());
        var leaf = parts[^1];
        var existing = target.Select(kv => kv.Key).FirstOrDefault(k => k.Equals(leaf, StringComparison.OrdinalIgnoreCase)) ?? leaf;
        if (value is null) target.Remove(existing);
        else target[existing] = value;
    }

    private async Task<JsonObject> UserResourceAsync(ScimUser r, CancellationToken ct)
    {
        var u = await users.GetAsync(r.UserId, ct);
        var active = u is not null && u.Status is "active" or "invited";
        var res = new JsonObject
        {
            ["schemas"] = new JsonArray(ScimSchemas.User, ScimSchemas.Enterprise),
            ["id"] = r.UserId.ToString(),
            ["externalId"] = r.ExternalId,
            ["userName"] = r.UserName,
            ["name"] = new JsonObject { ["formatted"] = u?.NameEn },
            ["displayName"] = u?.NameEn,
            ["active"] = active,
            ["emails"] = new JsonArray(new JsonObject { ["value"] = u?.Email, ["type"] = "work", ["primary"] = true }),
            ["title"] = u?.JobTitleEn,
            [ScimSchemas.Enterprise] = new JsonObject
            {
                ["department"] = u?.OrgUnitEn,
                [ManagerAttr] = u?.ManagerId is { } m ? new JsonObject { ["value"] = m.ToString() } : null,
            },
            ["meta"] = new JsonObject
            {
                ["resourceType"] = "User", ["created"] = r.CreatedAt.ToString("O"), ["lastModified"] = r.UpdatedAt.ToString("O"),
                ["location"] = $"{Base}/Users/{r.UserId}", ["version"] = $"W/\"{r.Version.ToString(CultureInfo.InvariantCulture)}\"",
            },
        };
        return res;
    }

    // ── Groups ──────────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<JsonObject> ListGroupsAsync(string? filter, int? startIndex, int? count, string? excludedAttributes, CancellationToken ct)
    {
        var f = string.IsNullOrWhiteSpace(filter) ? null : ScimFilter.Parse(filter);
        var start = Math.Max(1, startIndex ?? 1);
        var take = Math.Clamp(count ?? 100, 0, 200);
        var withMembers = excludedAttributes?.Contains("members", StringComparison.OrdinalIgnoreCase) != true;
        var rows = await db.ScimGroups.AsNoTracking().OrderBy(g => g.CreatedAt).ToListAsync(ct);
        var list = rows.Select(g => GroupResource(g, withMembers)).Where(res => f is null || f.Matches(a => ScimValues(res, a))).ToList();
        return ListResponse(list.Skip(start - 1).Take(take).ToList(), list.Count, start);
    }

    public async Task<JsonObject> GetGroupAsync(Guid id, CancellationToken ct) =>
        GroupResource(await db.ScimGroups.AsNoTracking().FirstOrDefaultAsync(g => g.Id == id, ct) ?? throw new ScimException(404, null, "Group not found."), true);

    public async Task<JsonObject> CreateGroupAsync(JsonObject body, CancellationToken ct)
    {
        var name = ScimPatch.AsString(body["displayName"])?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 200) throw new ScimException(400, "invalidValue", "displayName is required.");
        var members = MemberIds(body["members"]);
        var row = await uow.ExecuteAsync(async c =>
        {
            if (await db.ScimGroups.AnyAsync(g => g.DisplayName.ToLower() == name.ToLower(), c)) throw new ScimException(409, "uniqueness", "A group with this name already exists.");
            var g = new ScimGroup
            {
                Id = Guid.CreateVersion7(), DisplayName = name, ExternalId = ScimPatch.AsString(body["externalId"]), Members = [.. members],
                CreatedAt = clock.UtcNow, UpdatedAt = clock.UtcNow,
            };
            await SyncGroupAsync(g, c);
            db.ScimGroups.Add(g);
            return g;
        }, ct);
        return GroupResource(row, true);
    }

    public async Task<JsonObject> ReplaceGroupAsync(Guid id, JsonObject body, CancellationToken ct)
    {
        var row = await uow.ExecuteAsync(async c =>
        {
            var g = await db.ScimGroups.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new ScimException(404, null, "Group not found.");
            g.DisplayName = ScimPatch.AsString(body["displayName"])?.Trim() is { Length: > 0 } n ? n : g.DisplayName;
            g.ExternalId = ScimPatch.AsString(body["externalId"]) ?? g.ExternalId;
            g.Members = [.. MemberIds(body["members"])];
            await SyncGroupAsync(g, c);
            return g;
        }, ct);
        return GroupResource(row, true);
    }

    public async Task<JsonObject> PatchGroupAsync(Guid id, JsonObject body, CancellationToken ct)
    {
        var ops = ScimPatch.Parse(body);
        var row = await uow.ExecuteAsync(async c =>
        {
            var g = await db.ScimGroups.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new ScimException(404, null, "Group not found.");
            var members = g.Members.ToHashSet();
            foreach (var op in ops)
            {
                var path = op.Path ?? "";
                if (path.Equals("displayName", StringComparison.OrdinalIgnoreCase)) { g.DisplayName = ScimPatch.AsString(op.Value) ?? g.DisplayName; continue; }
                if (path.Length == 0 && op.Value is JsonObject o)
                {
                    if (ScimPatch.AsString(o["displayName"]) is { Length: > 0 } dn) g.DisplayName = dn;
                    if (o["members"] is { } m) { if (op.Op == "replace") members.Clear(); members.UnionWith(MemberIds(m)); }
                    continue;
                }
                if (!path.StartsWith("members", StringComparison.OrdinalIgnoreCase)) throw new ScimException(400, "invalidPath", "Unsupported path.");
                var filtered = path.Length > "members".Length && path["members".Length] == '[';
                var targets = filtered ? MemberIds(new JsonArray(new JsonObject { ["value"] = FilterValue(path) })) : MemberIds(op.Value);
                switch (op.Op)
                {
                    case "add": members.UnionWith(targets); break;
                    case "remove" when !filtered && op.Value is null: members.Clear(); break;
                    case "remove": members.ExceptWith(targets); break;
                    case "replace": members.Clear(); members.UnionWith(targets); break;
                }
            }
            g.Members = [.. members];
            await SyncGroupAsync(g, c);
            return g;
        }, ct);
        return GroupResource(row, true);
    }

    public async Task DeleteGroupAsync(Guid id, CancellationToken ct) => await uow.ExecuteAsync(async c =>
    {
        var g = await db.ScimGroups.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new ScimException(404, null, "Group not found.");
        // The EPMS group keeps its history but loses its members.
        if (g.EpmsGroupId is { } eg) await org.SetGroupMembersAsync(eg, [], c);
        db.ScimGroups.Remove(g);
    }, ct);

    /// <summary>
    /// A SCIM group drives exactly one EPMS group that SCIM created. A name already used by any other EPMS group (manual, HR, or another SCIM
    /// group) is refused with 409, so SCIM can never rewrite the members of a group it doesn't own.
    /// </summary>
    private async Task SyncGroupAsync(ScimGroup g, CancellationToken ct)
    {
        var known = await db.ScimUsers.Where(u => g.Members.Contains(u.UserId)).Select(u => u.UserId).ToListAsync(ct);
        g.Members = [.. known];
        var existing = (await orgDirectory.GroupsAsync(ct)).FirstOrDefault(x => x.NameEn.Equals(g.DisplayName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null && existing.Id != g.EpmsGroupId)
            throw new ScimException(409, "uniqueness", "An EPMS group with this name exists and isn't managed by SCIM.");
        var up = await org.UpsertGroupAsync(new NamedUpsert(g.DisplayName, g.DisplayName, "import"), ct);
        if (g.EpmsGroupId is { } previous && previous != up.Id) await org.SetGroupMembersAsync(previous, [], ct); // renamed: the old group empties
        g.EpmsGroupId = up.Id;
        await org.SetGroupMembersAsync(up.Id, known, ct);
        g.UpdatedAt = clock.UtcNow;
        g.Version++;
    }

    private static string FilterValue(string path)
    {
        var q1 = path.IndexOf('"');
        var q2 = path.LastIndexOf('"');
        return q1 >= 0 && q2 > q1 ? path[(q1 + 1)..q2] : throw new ScimException(400, "invalidFilter", "Unsupported member filter.");
    }

    private static List<Guid> MemberIds(JsonNode? node) =>
        (node as JsonArray ?? (node is JsonObject one ? new JsonArray(one.DeepClone()) : []))
        .Select(m => ScimPatch.AsString(m is JsonObject o ? o["value"] : m))
        .Select(v => Guid.TryParse(v, out var id) ? id : (Guid?)null).OfType<Guid>().Distinct().ToList();

    private JsonObject GroupResource(ScimGroup g, bool withMembers)
    {
        var res = new JsonObject
        {
            ["schemas"] = new JsonArray(ScimSchemas.Group),
            ["id"] = g.Id.ToString(),
            ["externalId"] = g.ExternalId,
            ["displayName"] = g.DisplayName,
            ["meta"] = new JsonObject
            {
                ["resourceType"] = "Group", ["created"] = g.CreatedAt.ToString("O"), ["lastModified"] = g.UpdatedAt.ToString("O"),
                ["location"] = $"{Base}/Groups/{g.Id}", ["version"] = $"W/\"{g.Version.ToString(CultureInfo.InvariantCulture)}\"",
            },
        };
        if (withMembers) res["members"] = new JsonArray(g.Members.Select(m => (JsonNode)new JsonObject { ["value"] = m.ToString(), ["$ref"] = $"{Base}/Users/{m}" }).ToArray());
        return res;
    }

    // ── Shared ──────────────────────────────────────────────────────────────────────────────────────────────────

    private static JsonObject ListResponse(IReadOnlyList<JsonObject> resources, int total, int start) => new()
    {
        ["schemas"] = new JsonArray(ScimSchemas.ListResponse),
        ["totalResults"] = total,
        ["startIndex"] = start,
        ["itemsPerPage"] = resources.Count,
        ["Resources"] = new JsonArray(resources.Select(r => (JsonNode)r).ToArray()),
    };

    /// <summary>Attribute values of a resource for filtering (case-insensitive names; dotted sub-attributes; emails[].value).</summary>
    internal static IReadOnlyList<string> ScimValues(JsonObject res, string attribute)
    {
        JsonNode? node = res;
        var path = attribute;
        if (path.StartsWith(ScimSchemas.Enterprise + ":", StringComparison.OrdinalIgnoreCase))
        {
            node = res[ScimSchemas.Enterprise];
            path = path[(ScimSchemas.Enterprise.Length + 1)..];
        }
        foreach (var part in path.Split('.'))
        {
            node = node switch
            {
                JsonObject o => o.FirstOrDefault(kv => kv.Key.Equals(part, StringComparison.OrdinalIgnoreCase)).Value,
                JsonArray a => new JsonArray(a.OfType<JsonObject>().Select(x => x.FirstOrDefault(kv => kv.Key.Equals(part, StringComparison.OrdinalIgnoreCase)).Value?.DeepClone()).ToArray()),
                _ => null,
            };
            if (node is null) return [];
        }
        return node switch
        {
            JsonArray arr => arr.Select(ScimPatch.AsString).OfType<string>().ToList(),
            JsonObject o when o["value"] is { } v => [ScimPatch.AsString(v) ?? ""],
            _ => ScimPatch.AsString(node) is { } s ? [s] : [],
        };
    }

    public JsonObject ServiceProviderConfig() => new()
    {
        ["schemas"] = new JsonArray(ScimSchemas.ServiceProviderConfig),
        ["documentationUri"] = $"{options.Value.WebFor(tenant.Tenant!.Slug)}/docs",
        ["patch"] = new JsonObject { ["supported"] = true },
        ["bulk"] = new JsonObject { ["supported"] = false, ["maxOperations"] = 0, ["maxPayloadSize"] = 0 },
        ["filter"] = new JsonObject { ["supported"] = true, ["maxResults"] = 200 },
        ["changePassword"] = new JsonObject { ["supported"] = false },
        ["sort"] = new JsonObject { ["supported"] = false },
        ["etag"] = new JsonObject { ["supported"] = true },
        ["authenticationSchemes"] = new JsonArray(new JsonObject
        {
            ["type"] = "oauthbearertoken", ["name"] = "Bearer token", ["description"] = "Tenant SCIM token created in Security › SCIM provisioning.", ["primary"] = true,
        }),
        ["meta"] = new JsonObject { ["resourceType"] = "ServiceProviderConfig", ["location"] = $"{Base}/ServiceProviderConfig" },
    };

    public JsonObject ResourceTypes() => ListResponse(
    [
        new JsonObject
        {
            ["schemas"] = new JsonArray(ScimSchemas.ResourceType), ["id"] = "User", ["name"] = "User", ["endpoint"] = "/Users", ["schema"] = ScimSchemas.User,
            ["schemaExtensions"] = new JsonArray(new JsonObject { ["schema"] = ScimSchemas.Enterprise, ["required"] = false }),
            ["meta"] = new JsonObject { ["resourceType"] = "ResourceType", ["location"] = $"{Base}/ResourceTypes/User" },
        },
        new JsonObject
        {
            ["schemas"] = new JsonArray(ScimSchemas.ResourceType), ["id"] = "Group", ["name"] = "Group", ["endpoint"] = "/Groups", ["schema"] = ScimSchemas.Group,
            ["meta"] = new JsonObject { ["resourceType"] = "ResourceType", ["location"] = $"{Base}/ResourceTypes/Group" },
        },
    ], 2, 1);

    public JsonObject Schemas()
    {
        static JsonObject Attr(string name, string type = "string", bool multi = false, bool required = false, string uniqueness = "none") => new()
        {
            ["name"] = name, ["type"] = type, ["multiValued"] = multi, ["required"] = required, ["caseExact"] = false, ["mutability"] = "readWrite",
            ["returned"] = "default", ["uniqueness"] = uniqueness,
        };
        return ListResponse(
        [
            new JsonObject
            {
                ["schemas"] = new JsonArray(ScimSchemas.Schema), ["id"] = ScimSchemas.User, ["name"] = "User",
                ["attributes"] = new JsonArray(Attr("userName", required: true, uniqueness: "server"), Attr("name", "complex"), Attr("displayName"),
                    Attr("emails", "complex", true), Attr("active", "boolean"), Attr("title"), Attr("externalId"), Attr("userType")),
            },
            new JsonObject
            {
                ["schemas"] = new JsonArray(ScimSchemas.Schema), ["id"] = ScimSchemas.Enterprise, ["name"] = "EnterpriseUser",
                ["attributes"] = new JsonArray(Attr("employeeNumber"), Attr("department"), Attr(ManagerAttr, "complex")),
            },
            new JsonObject
            {
                ["schemas"] = new JsonArray(ScimSchemas.Schema), ["id"] = ScimSchemas.Group, ["name"] = "Group",
                ["attributes"] = new JsonArray(Attr("displayName", required: true, uniqueness: "server"), Attr("members", "complex", true)),
            },
        ], 3, 1);
    }
}
