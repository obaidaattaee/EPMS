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
/// AUD-04: every successful read by a caller holding <c>audit.reads_logged</c> (the Auditor template) is written to the audit trail with
/// <c>actor_role = auditor</c> in its payload. Runs after the response, in its own transaction; a failure is logged, never surfaced.
/// </summary>
internal sealed class ReadAuditMiddleware(RequestDelegate next)
{
    // Session plumbing and polling are not "reads of content"; the audit explorer records its own reads (audit.viewed / audit.event_viewed).
    private static readonly string[] Skip = ["/api/v1/session", "/api/v1/me/badges", "/api/v1/ntf/inbox", "/api/v1/kernel/health", "/api/v1/audit/events"];

    public const string Action = "auditor.read";
    /// <summary>A label in the payload (AUD-04 "actor_role = auditor"), derived from the action key; never used for a check (SDC-23).</summary>
    private static readonly string ActorRole = Action[..Action.IndexOf('.')];

    public async Task InvokeAsync(HttpContext ctx, ICurrentUser user, ITenantContext tenant, IUnitOfWork uow, IAuditWriter audit, ILogger<ReadAuditMiddleware> log)
    {
        await next(ctx);
        var path = ctx.Request.Path.Value ?? "";
        if (!HttpMethods.IsGet(ctx.Request.Method) || !path.StartsWith("/api/v1/", StringComparison.Ordinal) || ctx.Response.StatusCode >= 400
            || !tenant.HasTenant || !user.IsAuthenticated || !user.Permissions.ContainsKey(KernelPermissions.ReadsLogged)
            || Skip.Any(s => path.StartsWith(s, StringComparison.Ordinal)))
            return;
        try
        {
            await uow.ExecuteAsync(_ =>
            {
                audit.Record(Action, "api_resource", Trim(path), after: new { actor_role = ActorRole, method = "GET", status = ctx.Response.StatusCode });
                return Task.CompletedTask;
            }, CancellationToken.None);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning(e, "Could not record an auditor read of {Path}", path);
        }
    }

    /// <summary>The path only (never the query string, which can hold search terms), ids kept, length capped.</summary>
    internal static string Trim(string path) => path.Length > 300 ? path[..300] : path;
}
