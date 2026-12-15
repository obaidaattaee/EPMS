using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Iam.Domain;
using Epms.Modules.Iam.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Iam.Application;

/// <summary>
/// Per-tenant principal cache in Valkey (60 s). Any role or user-role change bumps the tenant's epoch, so the next
/// request of every user reloads (M01 §5.2 "role changes take effect at the next request").
/// </summary>
public sealed class IamCache(ITenantCache cache)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);
    private const string EpochKey = "iam:epoch";

    public async Task<string> EpochAsync(CancellationToken ct) => await cache.GetAsync(EpochKey, ct) ?? "0";
    public Task BumpAsync(CancellationToken ct) => cache.SetAsync(EpochKey, Guid.NewGuid().ToString("N"), TimeSpan.FromDays(1), ct);

    internal async Task<CachedPrincipal?> GetAsync(string epoch, PrincipalRef subject, CancellationToken ct)
    {
        var json = await cache.GetAsync(Key(epoch, subject), ct);
        return json is null ? null : JsonSerializer.Deserialize<CachedPrincipal>(json);
    }

    internal Task SetAsync(string epoch, PrincipalRef subject, CachedPrincipal p, CancellationToken ct) =>
        cache.SetAsync(Key(epoch, subject), JsonSerializer.Serialize(p), Ttl, ct);

    private static string Key(string epoch, PrincipalRef s) => $"iam:p:{epoch}:{s.Kind}:{s.Value}";
}

internal sealed record CachedPrincipal(string UserId, string NameEn, string NameAr, string Status, bool IsExternal,
    Dictionary<string, string[]> Permissions, string[] RoleIds, string[] RoleKeys, string Lang, string Calendar, string Source)
{
    public ResolvedPrincipal ToResolved() => new(UserId, NameEn, NameAr, Status, IsExternal,
        Permissions.ToDictionary(kv => kv.Key, kv => (IReadOnlySet<string>)kv.Value.ToHashSet()), RoleIds, RoleKeys, Lang, Calendar, Source);
}

/// <summary>Resolves dev handles and session user ids to users with effective permissions from their roles.</summary>
internal sealed class IamPrincipalResolver(IamDbContext db, IamCache cache) : IPrincipalResolver
{
    public async Task<ResolvedPrincipal?> ResolveAsync(PrincipalRef subject, CancellationToken ct)
    {
        var epoch = await cache.EpochAsync(ct);
        if (await cache.GetAsync(epoch, subject, ct) is { } hit) return hit.ToResolved();

        var q = db.Users.AsNoTracking();
        var user = subject.Kind switch
        {
            PrincipalRefKind.Handle => await q.FirstOrDefaultAsync(u => u.Handle == subject.Value, ct),
            PrincipalRefKind.UserId when Guid.TryParse(subject.Value, out var id) => await q.FirstOrDefaultAsync(u => u.Id == id, ct),
            _ => null,
        };
        if (user is null) return null;

        var grants = await EffectivePermissions.LoadGrantsAsync(db, user.Id, ct);
        var p = new CachedPrincipal(user.Id.ToString(), user.NameEn, user.NameAr ?? user.NameEn, user.Status, user.IsExternal,
            PermissionMath.Union(grants.Select(g => g.Grants)).ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()),
            grants.Select(g => g.RoleId.ToString()).ToArray(),
            grants.OrderBy(g => g.SortOrder).Select(g => g.TemplateKey ?? g.Key).ToArray(),
            user.PreferredLanguage, user.CalendarPref, user.AuthSource);
        await cache.SetAsync(epoch, subject, p, ct);
        return p.ToResolved();
    }

    /// <summary>Batch form for fan-out: users and role links by chunk, every role's grants loaded once.</summary>
    public async Task<IReadOnlyDictionary<Guid, ResolvedPrincipal>> ResolveManyAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var roles = (await db.Roles.AsNoTracking().Include(r => r.Permissions).ToListAsync(ct))
            .ToDictionary(r => r.Id, r => (Role: r, Grants: (IReadOnlyDictionary<string, string>)r.Permissions.ToDictionary(x => x.PermissionKey, x => x.Scope)));
        var result = new Dictionary<Guid, ResolvedPrincipal>();
        foreach (var chunk in userIds.Distinct().Chunk(1000))
        {
            var users = await db.Users.AsNoTracking().Where(u => chunk.Contains(u.Id)).ToListAsync(ct);
            var links = (await db.UserRoles.AsNoTracking().Where(ur => chunk.Contains(ur.UserId)).Select(ur => new { ur.UserId, ur.RoleId }).ToListAsync(ct))
                .ToLookup(l => l.UserId, l => l.RoleId);
            foreach (var user in users)
            {
                var held = links[user.Id].Where(roles.ContainsKey).Select(id => roles[id]).OrderBy(r => r.Role.SortOrder).ToList();
                var union = PermissionMath.Union(held.Select(r => r.Grants));
                result[user.Id] = new ResolvedPrincipal(user.Id.ToString(), user.NameEn, user.NameAr ?? user.NameEn, user.Status, user.IsExternal,
                    union.ToDictionary(kv => kv.Key, kv => (IReadOnlySet<string>)kv.Value.ToHashSet()),
                    held.Select(r => r.Role.Id.ToString()).ToList(), held.Select(r => r.Role.TemplateKey ?? r.Role.Key).ToList(),
                    user.PreferredLanguage, user.CalendarPref, user.AuthSource);
            }
        }
        return result;
    }
}

public sealed record EffectivePermission(string Key, IReadOnlyList<string> Scopes, IReadOnlyList<EffectiveSource> Sources);
public sealed record EffectiveSource(Guid RoleId, string RoleKey, string NameEn, string NameAr, string Scope);

/// <summary>Union of a user's roles with the role each permission comes from (M01-US-16).</summary>
public static class EffectivePermissions
{
    internal sealed record RoleGrants(Guid RoleId, string Key, string? TemplateKey, string NameEn, string NameAr, int SortOrder,
        IReadOnlyDictionary<string, string> Grants);

    internal static async Task<IReadOnlyList<RoleGrants>> LoadGrantsAsync(IamDbContext db, Guid userId, CancellationToken ct)
    {
        var roles = await db.UserRoles.AsNoTracking().Where(ur => ur.UserId == userId)
            .Join(db.Roles.AsNoTracking().Include(r => r.Permissions), ur => ur.RoleId, r => r.Id, (_, r) => r)
            .ToListAsync(ct);
        return roles.Select(r => new RoleGrants(r.Id, r.Key, r.TemplateKey, r.NameEn, r.NameAr, r.SortOrder,
            r.Permissions.ToDictionary(p => p.PermissionKey, p => p.Scope))).ToList();
    }

    internal static async Task<IReadOnlyList<EffectivePermission>> ForUserAsync(IamDbContext db, Guid userId, CancellationToken ct)
    {
        var roles = await LoadGrantsAsync(db, userId, ct);
        var union = PermissionMath.Union(roles.Select(r => r.Grants));
        return union.OrderBy(kv => kv.Key).Select(kv => new EffectivePermission(kv.Key, kv.Value.OrderBy(s => s).ToList(),
            roles.Where(r => r.Grants.ContainsKey(kv.Key)).OrderBy(r => r.SortOrder)
                .Select(r => new EffectiveSource(r.RoleId, r.Key, r.NameEn, r.NameAr, r.Grants[kv.Key])).ToList())).ToList();
    }

    /// <summary>Effective permissions of every active user after an in-memory change (used by the last-admin guard).</summary>
    internal static async Task<bool> TenantKeepsAdminAsync(IamDbContext db, Func<Guid, IEnumerable<Guid>, IEnumerable<Guid>>? adjustRoles,
        Func<Guid, Dictionary<string, string>, Dictionary<string, string>>? adjustGrants, ISet<Guid>? deactivated, CancellationToken ct)
    {
        var active = await db.Users.AsNoTracking().Where(u => u.Status == UserStatus.Active).Select(u => u.Id).ToListAsync(ct);
        var links = await db.UserRoles.AsNoTracking().Where(ur => active.Contains(ur.UserId)).ToListAsync(ct);
        var roles = await db.Roles.AsNoTracking().Include(r => r.Permissions).ToListAsync(ct);
        var grants = roles.ToDictionary(r => r.Id, r =>
        {
            var g = r.Permissions.ToDictionary(p => p.PermissionKey, p => p.Scope);
            return (IReadOnlyDictionary<string, string>)(adjustGrants?.Invoke(r.Id, g) ?? g);
        });
        return active.Where(u => deactivated is null || !deactivated.Contains(u)).Any(u =>
        {
            var held = links.Where(l => l.UserId == u).Select(l => l.RoleId);
            if (adjustRoles is not null) held = adjustRoles(u, held);
            return LastAdminGuard.IsAdmin(PermissionMath.Union(held.Where(grants.ContainsKey).Select(r => grants[r])));
        });
    }
}

internal static class IamErrors
{
    public static void Register()
    {
        ErrorCatalog.Register("mfa_shared_account", "This sign-in account is also used by another organization, so its second factor can't be reset from here. Ask the platform operator.", "حساب الدخول هذا مستخدم أيضًا لدى جهة أخرى، لذا لا يمكن إعادة تعيين عامل التحقق الثاني من هنا. تواصل مع مشغّل المنصة.");
        ErrorCatalog.Register("mfa_managed_by_idp", "This person signs in through your identity provider, which manages their second factor. Reset it there.", "يسجّل هذا الشخص الدخول عبر مزوّد الهوية الخاص بجهتك، وهو من يدير عامل التحقق الثاني. أعد تعيينه هناك.");
        ErrorCatalog.Register("last_admin", "This change would leave the organization without an administrator.", "سيترك هذا التغيير الجهة بلا مسؤول نظام.");
        ErrorCatalog.Register("role_in_use", "This role is still assigned to users. Remove it from them first.", "هذا الدور ما زال مُسندًا لمستخدمين. أزله منهم أولًا.");
        ErrorCatalog.Register("scope_not_allowed", "This scope isn't allowed for the permission.", "هذا النطاق غير مسموح لهذه الصلاحية.");
        ErrorCatalog.Register("identity_provider_unavailable", "The identity service didn't accept the change. Nothing was saved; try again.", "لم تقبل خدمة الهوية التغيير. لم يُحفظ شيء؛ حاول مرة أخرى.");
        ErrorCatalog.Register("managed_by_idp", "This field is managed by your identity provider.", "هذا الحقل يُدار من مزود الهوية.");
        ErrorCatalog.Register("role_not_grantable", "You can't grant a role with more permissions than your own.", "لا يمكنك منح دور بصلاحيات تفوق صلاحياتك.");
        ErrorCatalog.Register("email_taken", "A user with this email already exists.", "يوجد مستخدم بهذا البريد الإلكتروني.");
        ErrorCatalog.Register("reason_required", "A reason and confirmation are required.", "السبب والتأكيد مطلوبان.");
        ErrorCatalog.Register("invalid_cidr", "One or more IP ranges are invalid.", "نطاق أو أكثر من عناوين IP غير صالح.");
        ErrorCatalog.Register("ip_not_allowed", "Access from your network isn't allowed.", "الوصول من شبكتك غير مسموح.");
        ErrorCatalog.Register("unknown_permission", "Unknown permission.", "صلاحية غير معروفة.");
        ErrorCatalog.Register("ip_lockout", "This allow-list doesn't include your current IP address, so saving it would lock you out.", "قائمة السماح هذه لا تتضمن عنوان IP الحالي، وحفظها سيمنعك من الدخول.");
        ErrorCatalog.Register("csrf_failed", "Your session check failed. Reload the page and try again.", "فشل التحقق من الجلسة. أعد تحميل الصفحة وحاول مرة أخرى.");
        ErrorCatalog.Register("signed_out_elsewhere", "You were signed out because you signed in on another device.", "تم تسجيل خروجك لأنك سجلت الدخول من جهاز آخر.");
        ErrorCatalog.Register("sso_not_configured", "Sign-in isn't configured for this environment.", "تسجيل الدخول غير مُعد في هذه البيئة.");
        ErrorCatalog.Register("login_expired", "The sign-in took too long. Try again.", "استغرق تسجيل الدخول وقتًا طويلًا. حاول مرة أخرى.");
        ErrorCatalog.Register("idp_error", "Your identity provider returned an error.", "أعاد مزود الهوية خطأ.");
        ErrorCatalog.Register("idp_unavailable", "The sign-in service isn't reachable right now.", "خدمة تسجيل الدخول غير متاحة حاليًا.");
    }
}
