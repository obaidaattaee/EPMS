using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Iam.Domain;
using Epms.Modules.Iam.Infrastructure;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Iam.Application;

public sealed record UnitDto(string Code, string En, string? Ar);
public sealed record RoleRefDto(Guid Id, string Key, string NameEn, string NameAr, string? TemplateKey, bool Baseline);
public sealed record UserDto(Guid Id, string NameEn, string? NameAr, string Email, UnitDto? Unit, string? JobTitleEn, string? JobTitleAr,
    Guid? ManagerId, string Status, string AuthSource, string EmploymentType, bool MfaEnrolled, DateTimeOffset? LastActiveAt,
    DateTimeOffset CreatedAt, IReadOnlyList<RoleRefDto> Roles, bool ManagedByIdp, long Version);
public sealed record UserStatsDto(int Active, int External, int MfaCoveragePct, int Leavers30d, int Invited, int Suspended, int Total);
public sealed record InviteUserRequest(string NameEn, string? NameAr, string Email, string? OrgUnitCode, IReadOnlyList<Guid>? Roles, bool External = false);
public sealed record UpdateUserRequest(string? NameEn, string? NameAr, string? Email, string? OrgUnitCode, IReadOnlyList<Guid>? Roles, string? Status);

public sealed class InviteUserValidator : AbstractValidator<InviteUserRequest>
{
    public InviteUserValidator()
    {
        RuleFor(x => x.NameEn).NotEmpty().MaximumLength(200).Label("Name (English)", "الاسم بالإنجليزية");
        RuleFor(x => x.NameAr).MaximumLength(200).Label("Name (Arabic)", "الاسم بالعربية");
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(254).Label("Email", "البريد الإلكتروني");
        RuleFor(x => x.OrgUnitCode).NotEmpty().Label("Department", "الإدارة");
    }
}

internal sealed record UserCursor(string Name, Guid Id);

/// <summary>User administration (M01 §6, §7.2).</summary>
public sealed class UserHandlers(
    IamDbContext db, IUnitOfWork uow, IAuditWriter audit, IOutbox outbox, IPermissionService permissions, ICurrentUser me,
    IClock clock, IamCache cache, TemplateData templates, SessionService sessions, IEnumerable<IOrgUnitSource> orgUnits,
    IIdentityAdmin identity, ITenantContext tenant, IPlanEntitlements entitlements)
{
    internal static readonly string[] AdminKeys = [IamPermissions.ConfigOrg, IamPermissions.UsersManage];

    public async Task<Page<UserDto>> ListAsync(string? q, string? orgUnit, string? status, string? source, Guid? role,
        string? cursor, int? limit, CancellationToken ct)
    {
        Guard.RequireAny(permissions, AdminKeys);
        var take = Cursor.Limit(limit);
        var c = Cursor.Decode<UserCursor>(cursor);
        var query = db.Users.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(q))
        {
            var like = $"%{q.Trim()}%";
            query = query.Where(u => EF.Functions.ILike(u.NameEn, like) || EF.Functions.ILike(u.NameAr ?? "", like) || EF.Functions.ILike(u.Email, like));
        }
        if (!string.IsNullOrWhiteSpace(orgUnit)) query = query.Where(u => u.OrgUnitCode == orgUnit);
        if (!string.IsNullOrWhiteSpace(status)) { var s = status.Split(','); query = query.Where(u => s.Contains(u.Status)); }
        if (!string.IsNullOrWhiteSpace(source)) { var s = source.Split(','); query = query.Where(u => s.Contains(u.AuthSource)); }
        if (role is { } rid) query = query.Where(u => db.UserRoles.Any(ur => ur.UserId == u.Id && ur.RoleId == rid));
        var total = await query.LongCountAsync(ct);
        if (c is not null) query = query.Where(u => string.Compare(u.NameEn, c.Name) > 0 || (u.NameEn == c.Name && u.Id.CompareTo(c.Id) > 0));
        var rows = await query.OrderBy(u => u.NameEn).ThenBy(u => u.Id).Take(take + 1).ToListAsync(ct);
        var next = rows.Count > take ? Cursor.Encode(new UserCursor(rows[take - 1].NameEn, rows[take - 1].Id)) : null;
        var page = rows.Take(take).ToList();
        return new Page<UserDto>(await ToDtosAsync(page, ct), next, total);
    }

    public async Task<UserStatsDto> StatsAsync(CancellationToken ct)
    {
        Guard.RequireAny(permissions, AdminKeys);
        var since = clock.UtcNow.AddDays(-30);
        var rows = await db.Users.AsNoTracking().GroupBy(_ => 1).Select(g => new
        {
            Total = g.Count(),
            Active = g.Count(u => u.Status == UserStatus.Active),
            External = g.Count(u => u.EmploymentType == EmploymentTypes.External && u.Status != UserStatus.Deactivated),
            ActiveMfa = g.Count(u => u.Status == UserStatus.Active && u.MfaEnrolled),
            Leavers = g.Count(u => u.Status == UserStatus.Deactivated && u.DeactivatedAt >= since),
            Invited = g.Count(u => u.Status == UserStatus.Invited),
            Suspended = g.Count(u => u.Status == UserStatus.Suspended),
        }).FirstOrDefaultAsync(ct);
        if (rows is null) return new UserStatsDto(0, 0, 0, 0, 0, 0, 0);
        return new UserStatsDto(rows.Active, rows.External, rows.Active == 0 ? 0 : (int)Math.Round(100.0 * rows.ActiveMfa / rows.Active),
            rows.Leavers, rows.Invited, rows.Suspended, rows.Total);
    }

    public async Task<IReadOnlyList<UnitDto>> UnitsAsync(CancellationToken ct)
    {
        // M02 owns org units; the units found on user rows are the fallback when it isn't loaded.
        if (orgUnits.FirstOrDefault() is { } source)
            return (await source.ListActiveAsync(ct)).Select(u => new UnitDto(u.Code, u.NameEn, u.NameAr)).OrderBy(u => u.En).ToList();
        return await UnitsFromUsersAsync(ct);
    }

    private async Task<IReadOnlyList<UnitDto>> UnitsFromUsersAsync(CancellationToken ct) =>
        (await db.Users.AsNoTracking().Where(u => u.OrgUnitCode != null)
            .Select(u => new { u.OrgUnitCode, u.OrgUnitEn, u.OrgUnitAr }).Distinct().ToListAsync(ct))
        // One entry per code: rows imported with only a code must not shadow the named department.
        .GroupBy(u => u.OrgUnitCode!)
        .Select(g => g.OrderBy(u => u.OrgUnitEn is null ? 1 : 0).ThenBy(u => u.OrgUnitAr is null ? 1 : 0).First())
        .Select(u => new UnitDto(u.OrgUnitCode!, u.OrgUnitEn ?? u.OrgUnitCode!, u.OrgUnitAr)).OrderBy(u => u.En).ToList();

    public async Task<UserDto> GetAsync(Guid id, CancellationToken ct)
    {
        if (me.UserId != id.ToString()) Guard.RequireAny(permissions, AdminKeys);
        var u = await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException();
        return (await ToDtosAsync([u], ct))[0];
    }

    public async Task<IReadOnlyList<EffectivePermission>> EffectiveAsync(Guid id, CancellationToken ct)
    {
        if (me.UserId != id.ToString()) Guard.RequireAny(permissions, [IamPermissions.UsersManage, IamPermissions.ConfigOrg]);
        if (!await db.Users.AnyAsync(u => u.Id == id, ct)) throw new NotFoundException();
        return await EffectivePermissions.ForUserAsync(db, id, ct);
    }

    public async Task<UserDto> InviteAsync(InviteUserRequest req, CancellationToken ct)
    {
        Guard.RequireAny(permissions, AdminKeys);
        await entitlements.CheckCanCreateAsync(QuotaKinds.Users, 1, ct); // TEN-05: at 100% inviting is refused (402); sign-in still works
        await new InviteUserValidator().ValidateAndThrowAsync(req, ct);
        var result = await uow.ExecuteAsync(async c =>
        {
            if (await db.Users.AnyAsync(u => u.Email.ToLower() == req.Email.Trim().ToLower(), c))
                throw new EpmsProblemException(409, "email_taken");
            var user = User.Create(req.Email, req.NameEn, req.NameAr, AuthSource.Local, UserStatus.Invited,
                req.External ? EmploymentTypes.External : EmploymentTypes.Employee, clock.UtcNow);
            var unit = await UnitAsync(req.OrgUnitCode, c);
            user.SetOrgUnit(null, unit?.Code ?? req.OrgUnitCode, unit?.En, unit?.Ar);
            db.Users.Add(user);
            var roleIds = req.Roles is { Count: > 0 } ? req.Roles.Distinct().ToList() : await DefaultRolesAsync(req.External, c);
            await AssignAsync(user, roleIds, "manual", c);
            audit.Record("iam.user.invited", "iam.user", user.Id.ToString(), after: Snapshot(user, roleIds));
            outbox.Publish(new UserProvisioned(user.Id, AuthSource.Local));
            outbox.Publish(new RolesChanged([user.Id], roleIds));
            // The local account and its set-up e-mail, inside the transaction: if Keycloak refuses, the invite isn't saved (502).
            await identity.InviteAsync(await Invitations.BuildAsync(db, user, tenant, c), c);
            return user;
        }, ct);
        await cache.BumpAsync(ct);
        return await GetAsync(result.Id, ct);
    }

    public async Task<UserDto> UpdateAsync(Guid id, UpdateUserRequest req, CancellationToken ct)
    {
        Guard.RequireAny(permissions, AdminKeys);
        var revoke = false;
        await uow.ExecuteAsync(async c =>
        {
            var user = await db.Users.Include(u => u.Roles).FirstOrDefaultAsync(u => u.Id == id, c) ?? throw new NotFoundException();
            var before = Snapshot(user, user.Roles.Select(r => r.RoleId));
            var fields = new List<string>();

            var wantsIdentity = (req.NameEn is not null && req.NameEn != user.NameEn) || (req.Email is not null && !req.Email.Equals(user.Email, StringComparison.OrdinalIgnoreCase))
                || (req.NameAr is not null && req.NameAr != (user.NameAr ?? ""));
            if (wantsIdentity)
            {
                if (AuthSource.ManagedExternally(user.AuthSource)) throw new EpmsProblemException(422, "managed_by_idp");
                if (req.Email is not null && await db.Users.AnyAsync(u => u.Id != id && u.Email.ToLower() == req.Email.Trim().ToLower(), c))
                    throw new EpmsProblemException(409, "email_taken");
                if (user.UpdateProfile(req.Email ?? user.Email, req.NameEn ?? user.NameEn, req.NameAr ?? user.NameAr, clock.UtcNow)) fields.Add("profile");
            }
            if (req.OrgUnitCode is not null && req.OrgUnitCode != user.OrgUnitCode)
            {
                var unit = await UnitAsync(req.OrgUnitCode, c);
                user.SetOrgUnit(user.OrgUnitId, unit?.Code ?? req.OrgUnitCode, unit?.En, unit?.Ar);
                user.Touch(clock.UtcNow);
                fields.Add("orgUnit");
            }
            if (req.Roles is not null)
            {
                var wanted = req.Roles.Distinct().ToHashSet();
                var current = user.Roles.Select(r => r.RoleId).ToHashSet();
                if (!wanted.SetEquals(current))
                {
                    if (!await EffectivePermissions.TenantKeepsAdminAsync(db, (u, held) => u == id ? wanted : held, null, null, c))
                        throw new EpmsProblemException(409, "last_admin");
                    await GuardGrantableAsync(wanted.Except(current), c);
                    user.Roles.RemoveAll(r => !wanted.Contains(r.RoleId));
                    await AssignAsync(user, wanted.Except(current).ToList(), "manual", c);
                    user.Touch(clock.UtcNow);
                    fields.Add("roles");
                    outbox.Publish(new RolesChanged([user.Id], wanted.Union(current).ToList()));
                }
            }
            if (req.Status is not null && req.Status != user.Status)
            {
                revoke = await ChangeStatusAsync(user, req.Status, c);
                fields.Add("status");
            }
            if (fields.Count == 0) return;
            audit.Record("iam.user.updated", "iam.user", user.Id.ToString(), before, Snapshot(user, user.Roles.Select(r => r.RoleId)));
            outbox.Publish(new UserUpdated(user.Id, fields));
        }, ct);
        if (revoke) await sessions.RevokeAllForUserAsync(id, "account_suspended", ct);
        await cache.BumpAsync(ct);
        return await GetAsync(id, ct);
    }

    public Task<UserDto> SuspendAsync(Guid id, CancellationToken ct) => UpdateAsync(id, new UpdateUserRequest(null, null, null, null, null, UserStatus.Suspended), ct);
    public Task<UserDto> ReactivateAsync(Guid id, CancellationToken ct) => UpdateAsync(id, new UpdateUserRequest(null, null, null, null, null, UserStatus.Active), ct);

    public async Task ResetMfaAsync(Guid id, CancellationToken ct)
    {
        Guard.RequireAny(permissions, AdminKeys);
        await uow.ExecuteAsync(async c =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, c) ?? throw new NotFoundException();
            // SSO users' second factor belongs to their own IdP; forcing Keycloak TOTP on them was QA-04.
            if (user.AuthSource != AuthSource.Local) throw new EpmsProblemException(422, "mfa_managed_by_idp");
            var result = await identity.ResetMfaAsync(user.Email, c);
            if (result == MfaResetResult.SharedAccount) throw new EpmsProblemException(409, "mfa_shared_account");
            user.MarkMfa(false);
            user.Touch(clock.UtcNow);
            audit.Record("iam.user.mfa_reset", "iam.user", user.Id.ToString(), before: new { mfa = true }, after: new { mfa = false, identityProvider = result == MfaResetResult.Reset ? "reset" : "no_account" });
            outbox.Publish(new UserUpdated(user.Id, ["mfa"]));
        }, ct);
        await sessions.RevokeAllForUserAsync(id, "mfa_reset", ct);
    }


    /// <summary>Applies a status change with the last-admin guard. Returns true when sessions must be revoked.</summary>
    private async Task<bool> ChangeStatusAsync(User user, string status, CancellationToken ct)
    {
        if (!UserStatus.All.Contains(status)) throw new ValidationFailedException(new Dictionary<string, string[]> { ["status"] = ["Unknown status."] });
        var now = clock.UtcNow;
        if (status is UserStatus.Suspended or UserStatus.Deactivated)
        {
            if (!await EffectivePermissions.TenantKeepsAdminAsync(db, null, null, new HashSet<Guid> { user.Id }, ct))
                throw new EpmsProblemException(409, "last_admin");
            if (status == UserStatus.Suspended) user.Suspend(now); else user.Deactivate(now);
            outbox.Publish(new UserDeactivated(user.Id, status, "admin"));
            return true;
        }
        var wasInactive = user.Status is UserStatus.Suspended or UserStatus.Deactivated;
        user.Activate(now);
        if (wasInactive) outbox.Publish(new UserReactivated(user.Id));
        return false;
    }

    /// <summary>Privilege-escalation guard: you can grant a role only if you hold roles.manage or already cover its permissions.</summary>
    internal async Task GuardGrantableAsync(IEnumerable<Guid> roleIds, CancellationToken ct)
    {
        if (permissions.Has(IamPermissions.RolesManage)) return;
        var ids = roleIds.ToList();
        var roles = await db.Roles.AsNoTracking().Include(r => r.Permissions).Where(r => ids.Contains(r.Id)).ToListAsync(ct);
        if (roles.Any(r => !PermissionMath.Covers(me.Permissions, r.Permissions.ToDictionary(p => p.PermissionKey, p => p.Scope))))
            throw new EpmsProblemException(403, "role_not_grantable");
    }

    private async Task AssignAsync(User user, IReadOnlyCollection<Guid> roleIds, string source, CancellationToken ct)
    {
        if (roleIds.Count == 0) return;
        var existing = await db.Roles.Where(r => roleIds.Contains(r.Id)).Select(r => r.Id).ToListAsync(ct);
        if (existing.Count != roleIds.Count) throw new ValidationFailedException(new Dictionary<string, string[]> { ["roles"] = ["Unknown role."] });
        foreach (var rid in roleIds)
            user.Roles.Add(new UserRole { UserId = user.Id, RoleId = rid, GrantedAt = clock.UtcNow, GrantedBy = me.UserId, Source = source });
    }

    private async Task<List<Guid>> DefaultRolesAsync(bool external, CancellationToken ct)
    {
        var key = external ? templates.ExternalTemplate : templates.BaselineTemplate;
        return await db.Roles.Where(r => r.TemplateKey == key).Select(r => r.Id).Take(1).ToListAsync(ct);
    }

    private async Task<UnitDto?> UnitAsync(string? code, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(code) ? null : (await UnitsAsync(ct)).FirstOrDefault(u => u.Code == code);

    internal async Task<IReadOnlyList<UserDto>> ToDtosAsync(IReadOnlyList<User> users, CancellationToken ct)
    {
        var ids = users.Select(u => u.Id).ToList();
        var links = await db.UserRoles.AsNoTracking().Where(ur => ids.Contains(ur.UserId)).ToListAsync(ct);
        var roleIds = links.Select(l => l.RoleId).Distinct().ToList();
        var roles = await db.Roles.AsNoTracking().Where(r => roleIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, ct);
        return users.Select(u => new UserDto(u.Id, u.NameEn, u.NameAr, u.Email,
            u.OrgUnitCode is null ? null : new UnitDto(u.OrgUnitCode, u.OrgUnitEn ?? u.OrgUnitCode, u.OrgUnitAr),
            u.JobTitleEn, u.JobTitleAr, u.ManagerId, u.Status, u.AuthSource, u.EmploymentType, u.MfaEnrolled, u.LastActiveAt, u.CreatedAt,
            links.Where(l => l.UserId == u.Id && roles.ContainsKey(l.RoleId)).Select(l => roles[l.RoleId]).OrderBy(r => r.SortOrder)
                .Select(r => new RoleRefDto(r.Id, r.Key, r.NameEn, r.NameAr, r.TemplateKey, r.TemplateKey == templates.BaselineTemplate)).ToList(),
            AuthSource.ManagedExternally(u.AuthSource), u.Version)).ToList();
    }

    private static object Snapshot(User u, IEnumerable<Guid> roles) =>
        new { u.Status, u.OrgUnitCode, u.EmploymentType, Roles = roles.OrderBy(r => r).ToArray() };
}

internal static class Guard
{
    public static void RequireAny(IPermissionService p, IReadOnlyList<string> keys)
    {
        if (keys.Any(p.Has)) return;
        p.Require(keys[0]); // throws 401/403 with the standard problem details
    }
}
