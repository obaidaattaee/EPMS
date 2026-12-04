using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Epms.Kernel.Security;

/// <summary>
/// Dev-only identity (removed in M01): X-Dev-User (persona id), X-Dev-Roles (comma list of seed bundles),
/// X-Dev-Permissions (extra keys, scope "all"), X-Dev-Org (claimed tenant slug; defaults to the subdomain tenant).
/// Honoured only when ASPNETCORE_ENVIRONMENT=Development AND Epms:DevAuth=true.
/// </summary>
internal sealed class DevAuthMiddleware(RequestDelegate next, IWebHostEnvironment env, IOptions<KernelOptions> options, RoleTemplates templates)
{
    private readonly bool _enabled = env.IsDevelopment() && options.Value.DevAuth;

    public Task InvokeAsync(HttpContext ctx, CurrentUser user)
    {
        if (!_enabled) return next(ctx);
        var userId = ctx.Request.Headers["X-Dev-User"].ToString();
        if (string.IsNullOrWhiteSpace(userId)) return next(ctx);

        var persona = templates.DevIdentities.FirstOrDefault(d => d.Id == userId);
        var rolesHeader = ctx.Request.Headers["X-Dev-Roles"].ToString();
        var bundles = string.IsNullOrWhiteSpace(rolesHeader)
            ? persona?.Roles ?? []
            : rolesHeader.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var perms = templates.Union(bundles).ToDictionary(kv => kv.Key, kv => (HashSet<string>)[.. kv.Value]);
        foreach (var extra in ctx.Request.Headers["X-Dev-Permissions"].ToString()
                     .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!perms.TryGetValue(extra, out var set)) perms[extra] = set = [];
            set.Add(Scope.All);
        }

        var org = ctx.Request.Headers["X-Dev-Org"].ToString();
        user.SignIn(userId, persona?.NameEn ?? userId, string.IsNullOrWhiteSpace(org) ? null : org.ToLowerInvariant(),
            perms.ToDictionary(kv => kv.Key, kv => (IReadOnlySet<string>)kv.Value), bundles);
        return next(ctx);
    }
}
