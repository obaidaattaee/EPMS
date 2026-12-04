using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Epms.Kernel.Security;

/// <summary>
/// Dev/test identity: X-Dev-User (a seeded user's handle, e.g. "u01"), X-Dev-Roles (comma list of seed bundles that
/// replace the user's roles), X-Dev-Permissions (extra keys, scope "all"), X-Dev-Org (claimed tenant slug).
/// Honoured only when ASPNETCORE_ENVIRONMENT=Development AND Epms:DevAuth=true; CI fails if any Helm values enable it.
/// The user and permissions are resolved inside the tenant by <see cref="IPrincipalResolver"/>, like a real session.
/// </summary>
internal sealed class DevAuthMiddleware(RequestDelegate next, IWebHostEnvironment env, IOptions<KernelOptions> options)
{
    private readonly bool _enabled = env.IsDevelopment() && options.Value.DevAuth;

    public Task InvokeAsync(HttpContext ctx, CurrentUser user)
    {
        if (!_enabled) return next(ctx);
        var handle = ctx.Request.Headers["X-Dev-User"].ToString();
        if (string.IsNullOrWhiteSpace(handle)) return next(ctx);

        static IReadOnlyList<string>? List(string header) => string.IsNullOrWhiteSpace(header)
            ? null
            : header.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var org = ctx.Request.Headers["X-Dev-Org"].ToString();
        user.Claim(new IdentityClaim(new PrincipalRef(PrincipalRefKind.Handle, handle.Trim()),
            string.IsNullOrWhiteSpace(org) ? null : org.ToLowerInvariant(), "dev",
            OverrideBundles: List(ctx.Request.Headers["X-Dev-Roles"].ToString()),
            ExtraPermissions: List(ctx.Request.Headers["X-Dev-Permissions"].ToString())));
        return next(ctx);
    }
}
