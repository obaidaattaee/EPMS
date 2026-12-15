using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Tenancy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Epms.Kernel.Security;

/// <summary>
/// An approved, time-boxed read grant (IAM-06): documents up to a classification ceiling in some org units, and/or named documents.
/// Read-only by construction: grants widen document visibility only, never add a mutating permission.
/// </summary>
public sealed record ElevatedGrant(Guid Id, string ClassificationCeiling, IReadOnlyList<string> OrgUnits, IReadOnlyList<Guid> DocumentIds, DateTimeOffset EndsAt);

/// <summary>
/// docs/14 <c>IElevatedAccessService.ActiveGrants(userId)</c>, implemented by M18. Consumed where access is decided (M03 document visibility).
/// A grant counts only while now is inside its window, so expiry is enforced at the end time even before the expiry job runs.
/// </summary>
public interface IElevatedAccessService
{
    Task<IReadOnlyList<ElevatedGrant>> ActiveGrantsAsync(Guid userId, CancellationToken ct);
}

internal sealed class NoElevatedAccess : IElevatedAccessService
{
    public Task<IReadOnlyList<ElevatedGrant>> ActiveGrantsAsync(Guid userId, CancellationToken ct) => Task.FromResult<IReadOnlyList<ElevatedGrant>>([]);
}

/// <summary>
/// Endpoint metadata for the AUD-04 read log. <see cref="RecordsOwn"/>: the endpoint writes its own read event (the audit explorer's first page
/// and drawer), so the middleware doesn't add a second one — unless the request carries <see cref="UnlessQuery"/> (e.g. a paging cursor).
/// <see cref="Skip"/>: polling plumbing that isn't a read of content (the elevated-access banner).
/// </summary>
public sealed record ReadAuditMetadata(bool RecordsOwn, bool Skip = false, string? UnlessQuery = null)
{
    public static readonly ReadAuditMetadata Polling = new(false, Skip: true);
}

/// <summary>
/// AUD-04: every successful read by a caller holding <c>audit.reads_logged</c> (the Auditor template) is written to the audit trail with
/// <c>actor_role = auditor</c> in its payload. Decided from the matched endpoint after routing (method, route pattern and metadata), never from
/// the raw path, so casing or encoding variants that still route are logged. Runs after the response, in its own transaction; a failure is logged,
/// never surfaced.
/// </summary>
internal sealed class ReadAuditMiddleware(RequestDelegate next)
{
    public const string Action = "auditor.read";
    /// <summary>A label in the payload (AUD-04 "actor_role = auditor"), derived from the action key; never used for a check (SDC-23).</summary>
    private static readonly string ActorRole = Action[..Action.IndexOf('.')];

    public async Task InvokeAsync(HttpContext ctx, ICurrentUser user, ITenantContext tenant, IUnitOfWork uow, IAuditWriter audit, ILogger<ReadAuditMiddleware> log)
    {
        await next(ctx);
        if (!ShouldLog(ctx, user, tenant)) return;
        var path = ctx.Request.Path.Value ?? "";
        try
        {
            await uow.ExecuteAsync(_ =>
            {
                audit.Record(Action, "api_resource", Trim(path), after: new
                {
                    actor_role = ActorRole, method = "GET", status = ctx.Response.StatusCode,
                    route = (ctx.GetEndpoint() as Microsoft.AspNetCore.Routing.RouteEndpoint)?.RoutePattern.RawText,
                });
                return Task.CompletedTask;
            }, CancellationToken.None);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning(e, "Could not record an auditor read of {Path}", path);
        }
    }

    internal static bool ShouldLog(HttpContext ctx, ICurrentUser user, ITenantContext tenant)
    {
        if (!HttpMethods.IsGet(ctx.Request.Method) || ctx.Response.StatusCode >= 400 || !tenant.HasTenant || !user.IsAuthenticated
            || !user.Permissions.ContainsKey(KernelPermissions.ReadsLogged))
            return false;
        // Only matched API endpoints (whatever the request's casing); the pattern is the one declared in code.
        if (ctx.GetEndpoint() is not Microsoft.AspNetCore.Routing.RouteEndpoint endpoint
            || endpoint.RoutePattern.RawText is not { } pattern || !pattern.TrimStart('/').StartsWith("api/v1/", StringComparison.OrdinalIgnoreCase))
            return false;
        var meta = endpoint.Metadata.GetMetadata<ReadAuditMetadata>();
        if (meta is null) return true;
        if (meta.Skip) return false;
        if (meta.RecordsOwn) return meta.UnlessQuery is { } q && ctx.Request.Query.ContainsKey(q) && !string.IsNullOrEmpty(ctx.Request.Query[q]);
        return true;
    }

    /// <summary>The path only (never the query string, which can hold search terms), ids kept, length capped.</summary>
    internal static string Trim(string path) => path.Length > 300 ? path[..300] : path;
}
