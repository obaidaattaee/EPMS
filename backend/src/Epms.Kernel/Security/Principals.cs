using Epms.Kernel.Api;
using Epms.Kernel.Tenancy;
using Microsoft.AspNetCore.Http;

namespace Epms.Kernel.Security;

/// <summary>How an authenticated caller was identified before the tenant was known.</summary>
public enum PrincipalRefKind
{
    /// <summary>Stable per-tenant handle (dev identities and tests only, e.g. "u01").</summary>
    Handle,
    /// <summary>EPMS user id (from the BFF session or a bearer token).</summary>
    UserId,
}

public sealed record PrincipalRef(PrincipalRefKind Kind, string Value);

/// <summary>The user behind a request, resolved inside the tenant. Permissions are already the effective union.</summary>
public sealed record ResolvedPrincipal(
    string UserId,
    string NameEn,
    string NameAr,
    string Status,
    bool IsExternal,
    IReadOnlyDictionary<string, IReadOnlySet<string>> Permissions,
    IReadOnlyList<string> RoleIds,
    IReadOnlyList<string> RoleLabels,
    string PreferredLanguage = "en",
    string CalendarPref = "gregorian",
    string AuthSource = "sso");

/// <summary>
/// Resolves a claimed identity to a user and effective permissions within the current tenant. The identity module
/// (M01) implements it from roles in the database; the kernel default maps dev handles to the seed templates.
/// </summary>
public interface IPrincipalResolver
{
    Task<ResolvedPrincipal?> ResolveAsync(PrincipalRef subject, CancellationToken ct);

    /// <summary>Resolves many users by id at once (notification fan-out, audience checks). Unknown ids are left out.</summary>
    async Task<IReadOnlyDictionary<Guid, ResolvedPrincipal>> ResolveManyAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var result = new Dictionary<Guid, ResolvedPrincipal>();
        foreach (var id in userIds.Distinct())
            if (await ResolveAsync(new PrincipalRef(PrincipalRefKind.UserId, id.ToString()), ct) is { } p) result[id] = p;
        return result;
    }
}

/// <summary>Kernel default (no identity module): dev handles get the permissions of their seed templates.</summary>
internal sealed class TemplatePrincipalResolver(RoleTemplates templates) : IPrincipalResolver
{
    public Task<ResolvedPrincipal?> ResolveAsync(PrincipalRef subject, CancellationToken ct)
    {
        var persona = templates.DevIdentities.FirstOrDefault(d => d.Id == subject.Value);
        if (persona is null) return Task.FromResult<ResolvedPrincipal?>(null);
        return Task.FromResult<ResolvedPrincipal?>(new ResolvedPrincipal(persona.Id, persona.NameEn, persona.NameAr, "active",
            false, templates.Union(persona.Roles), persona.Roles, persona.Roles));
    }
}

/// <summary>
/// Runs after tenant resolution: turns the claimed identity into the signed-in principal. Unknown users and users
/// who aren't active get 401 (their sessions are revoked by the identity module).
/// </summary>
internal sealed class PrincipalMiddleware(RequestDelegate next, RoleTemplates templates)
{
    public async Task InvokeAsync(HttpContext ctx, CurrentUser user, ITenantContext tenant, IPrincipalResolver resolver)
    {
        if (user.Claimed is not { } claim || !tenant.HasTenant) { await next(ctx); return; }
        var lang = RequestLanguage.Of(ctx);
        var p = await resolver.ResolveAsync(claim.Subject, ctx.RequestAborted);

        if (claim.OverrideBundles is null && claim.ExtraPermissions is null)
        {
            if (p is null) { await ProblemExceptionHandler.WriteAsync(ctx, 401, "unknown_user", lang); return; }
            if (p.Status != "active") { await ProblemExceptionHandler.WriteAsync(ctx, 401, "account_inactive", lang); return; }
            user.SignIn(p, claim);
        }
        else
        {
            // Dev/test override (Development + DevAuth only): explicit bundles replace the roles; extra keys add scope "all".
            var bundles = claim.OverrideBundles ?? p?.RoleLabels ?? [];
            var perms = (claim.OverrideBundles is null && p is not null ? p.Permissions : templates.Union(bundles))
                .ToDictionary(kv => kv.Key, kv => new HashSet<string>(kv.Value));
            foreach (var extra in claim.ExtraPermissions ?? [])
            {
                if (!perms.TryGetValue(extra, out var set)) perms[extra] = set = [];
                set.Add(Scope.All);
            }
            var basis = p ?? new ResolvedPrincipal(claim.Subject.Value, claim.Subject.Value, claim.Subject.Value, "active", false,
                new Dictionary<string, IReadOnlySet<string>>(), [], []);
            user.SignIn(basis with
            {
                Permissions = perms.ToDictionary(kv => kv.Key, kv => (IReadOnlySet<string>)kv.Value),
                RoleLabels = bundles,
            }, claim);
        }
        await next(ctx);
    }
}

/// <summary>An identity claimed before tenant resolution (dev headers now, the BFF session in M01).</summary>
public sealed record IdentityClaim(PrincipalRef Subject, string? Organization, string AuthMethod, string? SessionId = null,
    IReadOnlyList<string>? OverrideBundles = null, IReadOnlyList<string>? ExtraPermissions = null);
