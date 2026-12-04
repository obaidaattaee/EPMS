using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Flags;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Iam.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Iam.Application;

public sealed record MeTenantDto(Guid Id, string Slug, string NameEn, string NameAr, string TimeZone, string DefaultLanguage);
public sealed record MeUserDto(Guid Id, string NameEn, string? NameAr, string Email, string? JobTitleEn, string? JobTitleAr, UnitDto? Unit,
    Guid? ManagerId, string? ManagerNameEn, string? ManagerNameAr, string AuthSource, bool MfaEnrolled, bool IsExternal, bool ManagedByIdp);
public sealed record MePreferencesDto(string PreferredLanguage, string CalendarPref, string ThemePref);

/// <summary>
/// Shell bootstrap (M01 §6). Keeps M00's fields (userId, displayName, roleLabels, permissions, flags, tenant) and adds the
/// user, roles, preferences, auth method and the CSRF token for BFF-backed mutations.
/// </summary>
public sealed record MeDto(string UserId, string? DisplayName, string? DisplayNameAr, IReadOnlyList<string> RoleLabels,
    IReadOnlyList<RoleRefDto> Roles, IReadOnlyDictionary<string, IReadOnlyCollection<string>> Permissions, IReadOnlyDictionary<string, bool> Flags,
    MeTenantDto Tenant, MeUserDto? User, MePreferencesDto Preferences, string? AuthMethod, string? CsrfToken, bool DevAuth);

public sealed record UpdatePreferencesRequest(string? PreferredLanguage, string? CalendarPref, string? ThemePref);

public sealed class MeHandlers(IamDbContext db, ICurrentUser me, ITenantContext tenant, IFeatureFlags flags, IUnitOfWork uow, IAuditWriter audit,
    IOutbox outbox, IClock clock, IamCache cache, TemplateData templates)
{
    public async Task<MeDto> GetAsync(string? csrf, bool devAuth, CancellationToken ct)
    {
        var t = tenant.Tenant!;
        var user = Guid.TryParse(me.UserId, out var uid) ? await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uid, ct) : null;
        var roles = new List<RoleRefDto>();
        MeUserDto? userDto = null;
        if (user is not null)
        {
            roles = await db.UserRoles.AsNoTracking().Where(ur => ur.UserId == uid)
                .Join(db.Roles.AsNoTracking(), ur => ur.RoleId, r => r.Id, (_, r) => r).OrderBy(r => r.SortOrder)
                .Select(r => new RoleRefDto(r.Id, r.Key, r.NameEn, r.NameAr, r.TemplateKey, r.TemplateKey == templates.BaselineTemplate)).ToListAsync(ct);
            var manager = user.ManagerId is { } mid ? await db.Users.AsNoTracking().Where(u => u.Id == mid).Select(u => new { u.NameEn, u.NameAr }).FirstOrDefaultAsync(ct) : null;
            userDto = new MeUserDto(user.Id, user.NameEn, user.NameAr, user.Email, user.JobTitleEn, user.JobTitleAr,
                user.OrgUnitCode is null ? null : new UnitDto(user.OrgUnitCode, user.OrgUnitEn ?? user.OrgUnitCode, user.OrgUnitAr),
                user.ManagerId, manager?.NameEn, manager?.NameAr, user.AuthSource, user.MfaEnrolled, user.IsExternal,
                Domain.AuthSource.ManagedExternally(user.AuthSource));
        }
        return new MeDto(me.UserId!, me.DisplayName, me.DisplayNameAr, (me as CurrentUser)?.RoleLabels ?? [], roles,
            me.Permissions.ToDictionary(kv => kv.Key, kv => (IReadOnlyCollection<string>)kv.Value.OrderBy(s => s).ToArray()),
            await flags.AllAsync(ct), new MeTenantDto(t.Id, t.Slug, t.NameEn, t.NameAr, t.TimeZone, t.DefaultLanguage), userDto,
            new MePreferencesDto(user?.PreferredLanguage ?? me.PreferredLanguage, user?.CalendarPref ?? me.CalendarPref, user?.ThemePref ?? "system"),
            me.AuthMethod, csrf, devAuth);
    }

    public async Task<MePreferencesDto> UpdatePreferencesAsync(UpdatePreferencesRequest req, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (req.PreferredLanguage is not (null or "en" or "ar")) errors["preferredLanguage"] = ["en or ar"];
        if (req.CalendarPref is not (null or "gregorian" or "hijri" or "both")) errors["calendarPref"] = ["gregorian, hijri or both"];
        if (req.ThemePref is not (null or "light" or "dark" or "system")) errors["themePref"] = ["light, dark or system"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        if (!Guid.TryParse(me.UserId, out var uid)) throw new NotFoundException();
        var result = await uow.ExecuteAsync(async c =>
        {
            var u = await db.Users.FirstOrDefaultAsync(x => x.Id == uid, c) ?? throw new NotFoundException();
            var before = new MePreferencesDto(u.PreferredLanguage, u.CalendarPref, u.ThemePref);
            if (u.SetPreferences(req.PreferredLanguage, req.CalendarPref, req.ThemePref, clock.UtcNow))
            {
                audit.Record("iam.user.preferences", "iam.user", u.Id.ToString(), before, new MePreferencesDto(u.PreferredLanguage, u.CalendarPref, u.ThemePref));
                outbox.Publish(new UserUpdated(u.Id, ["preferences"]));
            }
            return new MePreferencesDto(u.PreferredLanguage, u.CalendarPref, u.ThemePref);
        }, ct);
        await cache.BumpAsync(ct);
        return result;
    }

    /// <summary>People picker for other modules. External users can't enumerate people (M01-US-03).</summary>
    public async Task<IReadOnlyList<UserSummary>> LookupAsync(string? q, IUserDirectory directory, CancellationToken ct)
    {
        if (me.IsExternal) throw new ForbiddenException();
        return await directory.FindAsync(q ?? "", 20, ct);
    }
}
