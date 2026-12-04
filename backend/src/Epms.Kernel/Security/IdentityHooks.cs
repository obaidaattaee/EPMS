using Epms.Kernel.Api;
using Epms.Kernel.Tenancy;
using Microsoft.AspNetCore.Http;

namespace Epms.Kernel.Security;

/// <summary>Outcome of an identity source: a claim, a refusal (error code + status), or nothing for this request.</summary>
public sealed record IdentityResult(IdentityClaim? Claim, int Status = 0, string? ErrorCode = null)
{
    public static readonly IdentityResult None = new((IdentityClaim?)null);
    public static IdentityResult Refuse(int status, string code) => new(null, status, code);
}

/// <summary>
/// Claims an identity before the tenant is resolved (the BFF session cookie in M01; bearer tokens later).
/// Runs only when no earlier source (e.g. dev headers) has claimed one. Sources run in registration order.
/// </summary>
public interface IIdentitySource
{
    ValueTask<IdentityResult> ClaimAsync(HttpContext ctx, CancellationToken ct);
}

/// <summary>
/// Per-request checks after the principal is signed in (IP allow-list, CSRF, session touch). Returning an error code
/// stops the request with that status. Guards must not depend on role names (SDC-23).
/// </summary>
public interface IRequestGuard
{
    ValueTask<(int Status, string Code)?> CheckAsync(HttpContext ctx, ICurrentUser user, CancellationToken ct);
}

internal sealed class IdentitySourceMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext ctx, CurrentUser user, IEnumerable<IIdentitySource> sources)
    {
        if (user.Claimed is null)
            foreach (var source in sources)
            {
                var r = await source.ClaimAsync(ctx, ctx.RequestAborted);
                if (r.ErrorCode is { } code)
                {
                    await ProblemExceptionHandler.WriteAsync(ctx, r.Status, code, RequestLanguage.Of(ctx));
                    return;
                }
                if (r.Claim is { } claim) { user.Claim(claim); break; }
            }
        await next(ctx);
    }
}

internal sealed class RequestGuardMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext ctx, CurrentUser user, ITenantContext tenant, IEnumerable<IRequestGuard> guards)
    {
        if (tenant.HasTenant)
            foreach (var g in guards)
                if (await g.CheckAsync(ctx, user, ctx.RequestAborted) is { } fail)
                {
                    await ProblemExceptionHandler.WriteAsync(ctx, fail.Status, fail.Code, RequestLanguage.Of(ctx));
                    return;
                }
        await next(ctx);
    }
}
