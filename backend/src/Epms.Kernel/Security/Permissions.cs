using System.Reflection;
using System.Text.Json;
using Epms.Kernel.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Kernel.Security;

/// <summary>Permission scopes from SRS §10. "all" is the widest.</summary>
public static class Scope
{
    public const string All = "all";
    public const string Own = "own";
    public const string OwnDocs = "own_docs";
    public const string Assigned = "asg";
    public const string Team = "team";
    public const string Audience = "aud";
    public const string View = "view";
    public const string Cases = "cases";
    public const string ConfigEvents = "config_events";
}

/// <summary>Kernel-owned permission keys. Other modules register theirs via their own Contracts (M01 catalogue).</summary>
public static class KernelPermissions
{
    public const string AuditVerify = "audit.verify";
    /// <summary>AUD-04: every read by a holder is audited with actor_role = auditor (seeded on the Auditor template).</summary>
    public const string ReadsLogged = "audit.reads_logged";
    public const string ImportRun = "import.run";
    public const string SelfService = "self.service";
}

public enum ActorType { User, System, Operator, ApiClient }

/// <summary>The caller. Effective permissions are the union over all roles (SDC-23). Never inspect role keys.</summary>
public interface ICurrentUser
{
    bool IsAuthenticated { get; }
    string? UserId { get; }
    string? DisplayName { get; }
    ActorType ActorType { get; }
    /// <summary>Organization (tenant slug) claimed by the identity; checked against the subdomain.</summary>
    string? Organization { get; }
    IReadOnlyDictionary<string, IReadOnlySet<string>> Permissions { get; }
    /// <summary>Arabic display name (the English one is <see cref="DisplayName"/>).</summary>
    string? DisplayNameAr { get; }
    /// <summary>Role ids, for display only. Never use them for checks (SDC-23).</summary>
    IReadOnlyList<string> RoleIds { get; }
    string PreferredLanguage { get; }
    string CalendarPref { get; }
    bool IsExternal { get; }
    /// <summary>"sso", "local", "dev" or "api".</summary>
    string? AuthMethod { get; }
    /// <summary>BFF session id (null for bearer and system callers).</summary>
    string? SessionId { get; }
}

public sealed class CurrentUser : ICurrentUser
{
    public bool IsAuthenticated { get; private set; }
    public string? UserId { get; private set; }
    public string? DisplayName { get; private set; }
    public ActorType ActorType { get; private set; } = ActorType.System;
    public string? Organization { get; private set; }
    public IReadOnlyDictionary<string, IReadOnlySet<string>> Permissions { get; private set; } =
        new Dictionary<string, IReadOnlySet<string>>();

    /// <summary>Roles shown in the UI footer only (labels). Not used for any check.</summary>
    public IReadOnlyList<string> RoleLabels { get; private set; } = [];
    public string? DisplayNameAr { get; private set; }
    public IReadOnlyList<string> RoleIds { get; private set; } = [];
    public string PreferredLanguage { get; private set; } = "en";
    public string CalendarPref { get; private set; } = "gregorian";
    public bool IsExternal { get; private set; }
    public string? AuthMethod { get; private set; }
    public string? SessionId { get; private set; }

    /// <summary>Identity claimed before the tenant is known; resolved by <see cref="PrincipalMiddleware"/>.</summary>
    public IdentityClaim? Claimed { get; private set; }

    public void Claim(IdentityClaim claim)
    {
        Claimed = claim;
        Organization = claim.Organization;
    }

    public void SignIn(ResolvedPrincipal p, IdentityClaim claim)
    {
        SignIn(p.UserId, p.NameEn, claim.Organization, p.Permissions, p.RoleLabels, p.ActorType);
        (DisplayNameAr, RoleIds, PreferredLanguage, CalendarPref, IsExternal, AuthMethod, SessionId) =
            (p.NameAr, p.RoleIds, p.PreferredLanguage, p.CalendarPref, p.IsExternal, claim.AuthMethod, claim.SessionId);
    }

    public void SignIn(string userId, string? displayName, string? organization,
        IReadOnlyDictionary<string, IReadOnlySet<string>> permissions, IReadOnlyList<string> roleLabels,
        ActorType actorType = ActorType.User)
    {
        IsAuthenticated = true;
        (UserId, DisplayName, Organization, Permissions, RoleLabels, ActorType) =
            (userId, displayName, organization, permissions, roleLabels, actorType);
    }

    public void AsSystem(string jobName)
    {
        IsAuthenticated = false;
        (UserId, ActorType) = ($"system:{jobName}", ActorType.System);
    }
}

public interface IPermissionService
{
    bool Has(string permission);
    /// <summary>True if the caller holds the permission with at least one of the given scopes.</summary>
    bool HasAnyScope(string permission, params string[] scopes);
    IReadOnlySet<string> ScopesOf(string permission);
    /// <summary>Throws 403 when the permission is missing (or missing in all of the given scopes).</summary>
    void Require(string permission, params string[] scopes);
}

internal sealed class PermissionService(ICurrentUser user) : IPermissionService
{
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    public bool Has(string permission) => user.IsAuthenticated && user.Permissions.ContainsKey(permission);

    public bool HasAnyScope(string permission, params string[] scopes) =>
        Has(permission) && (scopes.Length == 0 || scopes.Any(s => user.Permissions[permission].Contains(s)));

    public IReadOnlySet<string> ScopesOf(string permission) =>
        user.Permissions.TryGetValue(permission, out var s) ? s : None;

    public void Require(string permission, params string[] scopes)
    {
        if (!user.IsAuthenticated) throw new EpmsProblemException(401, "unauthenticated");
        if (!HasAnyScope(permission, scopes)) throw new ForbiddenException();
    }
}

/// <summary>Scope helpers (Own / Asg / Team / Aud) that build list filters from the caller's scopes.</summary>
public static class ScopeFilter
{
    /// <summary>
    /// Returns which rows the caller may see for a permission: everything (All), or the subset the
    /// supplied predicates describe. Modules combine the predicates into their query (SDC-05).
    /// </summary>
    public static ScopeDecision Decide(IPermissionService permissions, string permission)
    {
        var scopes = permissions.ScopesOf(permission);
        if (scopes.Count == 0) return ScopeDecision.Nothing;
        if (scopes.Contains(Scope.All) || scopes.Contains(Scope.View)) return ScopeDecision.Everything;
        return new ScopeDecision(false, scopes);
    }
}

public sealed record ScopeDecision(bool All, IReadOnlySet<string> Scopes)
{
    public static readonly ScopeDecision Nothing = new(false, new HashSet<string>());
    public static readonly ScopeDecision Everything = new(true, new HashSet<string> { Scope.All });
    public bool None => !All && Scopes.Count == 0;
    public bool Includes(string scope) => All || Scopes.Contains(scope);
}

/// <summary>SRS §10 seed templates (checked-in JSON shared with the frontend). Seed data only.</summary>
public sealed class RoleTemplates
{
    public required IReadOnlyList<string> PermissionKeys { get; init; }
    public required IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Templates { get; init; }
    public required IReadOnlyList<DevIdentity> DevIdentities { get; init; }

    public sealed record DevIdentity(string Id, string NameEn, string NameAr, string[] Roles);

    public static RoleTemplates Load()
    {
        using var stream = typeof(RoleTemplates).Assembly.GetManifestResourceStream("Epms.Kernel.role-templates.json")
            ?? throw new InvalidOperationException("role-templates.json is not embedded.");
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        var templates = new Dictionary<string, IReadOnlyDictionary<string, string>>();
        foreach (var t in root.GetProperty("templates").EnumerateObject())
            templates[t.Name] = t.Value.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        return new RoleTemplates
        {
            PermissionKeys = root.GetProperty("permissions").EnumerateArray().Select(e => e.GetString()!).ToList(),
            Templates = templates,
            DevIdentities = root.GetProperty("devIdentities").EnumerateArray().Select(e => new DevIdentity(
                e.GetProperty("id").GetString()!, e.GetProperty("nameEn").GetString()!, e.GetProperty("nameAr").GetString()!,
                e.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!).ToArray())).ToList(),
        };
    }

    /// <summary>Union of the permission → scopes of the given bundles.</summary>
    public IReadOnlyDictionary<string, IReadOnlySet<string>> Union(IEnumerable<string> bundles)
    {
        var result = new Dictionary<string, HashSet<string>>();
        foreach (var b in bundles)
        {
            if (!Templates.TryGetValue(b, out var perms)) continue;
            foreach (var (key, scope) in perms)
            {
                if (!result.TryGetValue(key, out var set)) result[key] = set = [];
                set.Add(scope);
            }
        }
        return result.ToDictionary(kv => kv.Key, kv => (IReadOnlySet<string>)kv.Value);
    }
}

public static class PermissionEndpointExtensions
{
    /// <summary>Server-side permission check on an endpoint (SDC-05). Permission keys only — never roles.</summary>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, string permission, params string[] scopes)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.WithMetadata(new RequiredPermissionAttribute(permission, scopes));
        builder.AddEndpointFilter(async (ctx, next) =>
        {
            ctx.HttpContext.RequestServices.GetRequiredService<IPermissionService>().Require(permission, scopes);
            return await next(ctx);
        });
        return builder;
    }

    /// <summary>Endpoint needs an authenticated user (any permission).</summary>
    public static TBuilder RequireUser<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
    {
        builder.WithMetadata(new RequiresUserAttribute());
        builder.AddEndpointFilter(async (ctx, next) =>
        {
            if (!ctx.HttpContext.RequestServices.GetRequiredService<ICurrentUser>().IsAuthenticated)
                throw new EpmsProblemException(401, "unauthenticated");
            return await next(ctx);
        });
        return builder;
    }
}

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class RequiredPermissionAttribute(string permission, string[] scopes) : Attribute
{
    public string Permission { get; } = permission;
    public string[] Scopes { get; } = scopes;
}

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class RequiresUserAttribute : Attribute;

/// <summary>Marks endpoints that intentionally skip tenant resolution (health, OpenAPI).</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class TenantlessAttribute : Attribute;

internal static class AssemblyMarker
{
    public static readonly Assembly Kernel = typeof(AssemblyMarker).Assembly;
}
