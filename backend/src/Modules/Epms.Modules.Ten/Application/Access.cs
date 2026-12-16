using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Notifications;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Ten.Contracts;
using Epms.Modules.Ten.Domain;
using Epms.Modules.Ten.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Epms.Modules.Ten.Application;

public sealed record AccessRequestDto(Guid Id, Guid TenantId, string TenantSlug, string TenantNameEn, string TenantNameAr, string Reason, string? TicketRef,
    int WindowHours, string Status, bool Active, string RequestedBy, DateTimeOffset RequestedAt, DateTimeOffset? DecidedAt, DateTimeOffset? StartsAt,
    DateTimeOffset? EndsAt, int? RemainingMinutes);
public sealed record CreateAccessRequest(Guid? TenantId, string? Reason, string? TicketRef, int? WindowHours);
public sealed record SessionLinkDto(string Url);
public sealed record TenantAccessRowDto(Guid Id, string OperatorName, string Reason, string? TicketRef, int WindowHours, string Status, bool Active,
    DateTimeOffset RequestedAt, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt);

/// <summary>Operator side of TEN-09: ask for time-boxed, read-only access; open the tenant once a tenant admin approved.</summary>
public sealed class OperatorAccessService(PlatformDb db, OperatorContext ctx, OperatorAudit audit, TenantScopes scopes, IClock clock,
    IConnectionMultiplexer redis, TenantUrls urls)
{
    public async Task<IReadOnlyList<AccessRequestDto>> ListAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var now = clock.UtcNow;
        return await Sql.ListAsync(conn, null, """
            SELECT r.id, r.tenant_id, t.slug, t.name_en, t.name_ar, r.reason, r.ticket_ref, r.window_hours, r.status, r.operator_name, r.requested_at,
                   r.decided_at, r.starts_at, r.ends_at
            FROM ten.operator_access_request r JOIN kernel.tenant t ON t.id = r.tenant_id
            WHERE t.status <> 'purged' ORDER BY r.requested_at DESC LIMIT 500
            """, r =>
        {
            var status = r.GetString(8);
            var (starts, ends) = (r.D(12), r.D(13));
            return new AccessRequestDto(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.S(6), r.GetInt32(7),
                GrantWindow.Effective(status, ends, now), GrantWindow.IsActive(status, starts, ends, now), r.GetString(9), r.GetFieldValue<DateTimeOffset>(10),
                r.D(11), starts, ends, GrantWindow.RemainingMinutes(status, starts, ends, now));
        }, ct);
    }

    public async Task<AccessRequestDto> CreateAsync(CreateAccessRequest req, CancellationToken ct)
    {
        var op = ctx.Required;
        var errors = new Dictionary<string, string[]>();
        if (req.TenantId is null) errors["tenantId"] = ["required"];
        if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Trim().Length < 10 || req.Reason.Trim().Length > 500) errors["reason"] = ["10-500 characters"];
        if (req.WindowHours is null || !GrantWindow.AllowedHours.Contains(req.WindowHours.Value)) errors["windowHours"] = ["2, 4 or 8"];
        if (req.TicketRef is { Length: > 64 }) errors["ticketRef"] = ["max 64"];
        Validation.Require(errors);
        var tenantId = req.TenantId!.Value;
        var reason = req.Reason!.Trim();
        var id = Guid.CreateVersion7();
        await db.InTransactionAsync(async (conn, tx) =>
        {
            var status = await Sql.ListAsync(conn, tx, "SELECT status FROM kernel.tenant WHERE id = $1", r => r.GetString(0), ct, tenantId);
            if (status.Count == 0) throw new NotFoundException();
            if (!TenantStatuses.Usable(status[0])) throw new EpmsProblemException(409, "invalid_tenant_status");
            await Sql.ExecAsync(conn, tx, """
                INSERT INTO ten.operator_access_request (id, tenant_id, operator_id, operator_handle, operator_name, reason, ticket_ref, window_hours, status, requested_at)
                VALUES ($1, $2, $3, $4, $5, $6, $7, $8, 'pending', $9)
                """, ct, id, tenantId, op.Id, op.Handle, op.Name, reason, string.IsNullOrWhiteSpace(req.TicketRef) ? null : req.TicketRef.Trim(),
                req.WindowHours!.Value, clock.UtcNow);
            await audit.PlatformAsync(op, "operator.access_requested", "operator_access", id.ToString(), tenantId, null,
                new { reason, window_hours = req.WindowHours, ticket = req.TicketRef }, ct, conn, tx);
            return true;
        }, ct);
        // The tenant sees it too: its own log, a notification to whoever can approve (e-mail + in-app, M07), and the event.
        await scopes.RunAsync(tenantId, op, async (sp, c) =>
        {
            var approvers = (await sp.GetRequiredService<IUserDirectory>().ListByPermissionAsync(TenPermissions.OperatorAccessApprove, c))
                .Where(u => u.Status == "active").Select(u => u.Id).ToList();
            await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(async cc =>
            {
                sp.GetRequiredService<IAuditWriter>().Record("operator.access_requested", "operator_access", id.ToString(),
                    after: new { reason, window_hours = req.WindowHours, operator_name = op.Name });
                sp.GetRequiredService<IOutbox>().Publish(new OperatorAccessRequested(tenantId, id, req.WindowHours!.Value));
                if (approvers.Count > 0)
                    await sp.GetRequiredService<INotifier>().RaiseAsync(new NotificationRequest("operator.access_requested", approvers,
                        new NotificationObject("operator_access", id.ToString()), new Dictionary<string, string>
                        {
                            ["operator.name"] = op.Name, ["reason"] = reason, ["window_hours"] = req.WindowHours!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        }, $"operator-access:{id}"), cc);
            }, c);
        }, ct);
        return (await ListAsync(ct)).First(x => x.Id == id);
    }

    /// <summary>A one-time link (2 minutes) that opens the tenant's web app read-only under this grant.</summary>
    public async Task<SessionLinkDto> SessionLinkAsync(Guid requestId, CancellationToken ct)
    {
        var op = ctx.Required;
        var row = (await ListAsync(ct)).FirstOrDefault(r => r.Id == requestId) ?? throw new NotFoundException();
        await using (var conn = await db.OpenAsync(ct))
        {
            var mine = await Sql.ScalarLongAsync(conn, null, "SELECT count(*) FROM ten.operator_access_request WHERE id = $1 AND operator_id = $2", ct, requestId, op.Id);
            if (mine == 0 || !row.Active)
            {
                await audit.BothAsync(op, row.TenantId, "operator.access_refused", "operator_access", requestId.ToString(), new { reason = "no_active_grant" }, ct);
                throw new EpmsProblemException(403, "operator_access_required");
            }
        }
        var token = OperatorOidcClient.RandomToken();
        await redis.GetDatabase().StringSetAsync(OperatorGrantSessions.LinkKey(token),
            JsonSerializer.Serialize(new OperatorGrantSessions.Link(requestId, op.Id, row.TenantId, row.TenantSlug)), TimeSpan.FromMinutes(2));
        return new SessionLinkDto($"{urls.Web(row.TenantSlug)}/bff/operator-session?token={Uri.EscapeDataString(token)}");
    }
}

/// <summary>Tenant side of TEN-09: approve, deny, revoke (permission operator_access.approve). Every decision lands in both logs.</summary>
public sealed class TenantAccessService(DbSession session, IUnitOfWork uow, ITenantContext tenant, ICurrentUser me, IPermissionService permissions,
    IAuditWriter audit, IOutbox outbox, IClock clock, OperatorAudit platform)
{
    public async Task<IReadOnlyList<TenantAccessRowDto>> ListAsync(CancellationToken ct)
    {
        permissions.Require(TenPermissions.OperatorAccessApprove);
        var conn = await session.OpenAsync(ct);
        var now = clock.UtcNow;
        return await Sql.ListAsync(conn, session.Transaction, """
            SELECT id, operator_name, reason, ticket_ref, window_hours, status, requested_at, starts_at, ends_at FROM ten.operator_access_request
            WHERE tenant_id = $1 ORDER BY requested_at DESC LIMIT 200
            """, r => new TenantAccessRowDto(r.GetGuid(0), r.GetString(1), r.GetString(2), r.S(3), r.GetInt32(4), GrantWindow.Effective(r.GetString(5), r.D(8), now),
                GrantWindow.IsActive(r.GetString(5), r.D(7), r.D(8), now), r.GetFieldValue<DateTimeOffset>(6), r.D(7), r.D(8)), ct, tenant.TenantId);
    }

    public Task<TenantAccessRowDto> ApproveAsync(Guid id, CancellationToken ct) => DecideAsync(id, "approve", ct);
    public Task<TenantAccessRowDto> DenyAsync(Guid id, CancellationToken ct) => DecideAsync(id, "deny", ct);
    public Task<TenantAccessRowDto> RevokeAsync(Guid id, CancellationToken ct) => DecideAsync(id, "revoke", ct);

    private async Task<TenantAccessRowDto> DecideAsync(Guid id, string decision, CancellationToken ct)
    {
        permissions.Require(TenPermissions.OperatorAccessApprove);
        var now = clock.UtcNow;
        var actor = me.UserId ?? "unknown";
        await uow.ExecuteAsync(async c =>
        {
            var conn = await session.OpenAsync(c);
            var row = (await Sql.ListAsync(conn, session.Transaction,
                "SELECT status, window_hours, starts_at, ends_at FROM ten.operator_access_request WHERE id = $1 AND tenant_id = $2 FOR UPDATE",
                r => (Status: r.GetString(0), Hours: r.GetInt32(1), Starts: r.D(2), Ends: r.D(3)), c, id, tenant.TenantId)).FirstOrDefault();
            if (row.Status is null) throw new NotFoundException();
            switch (decision)
            {
                case "approve" when row.Status == "pending":
                    var (s, e) = GrantWindow.Open(now, row.Hours);
                    await Sql.ExecAsync(conn, session.Transaction, """
                        UPDATE ten.operator_access_request SET status = 'approved', decided_by = $2, decided_at = $3, starts_at = $3, ends_at = $4 WHERE id = $1
                        """, c, id, actor, now, e);
                    audit.Record("operator.access_approve", "operator_access", id.ToString(), new { status = "pending" }, new { status = "approved", ends_at = e, minutes = row.Hours * 60 });
                    outbox.Publish(new OperatorAccessGranted(tenant.TenantId, id, e));
                    break;
                case "deny" when row.Status == "pending":
                    await Sql.ExecAsync(conn, session.Transaction,
                        "UPDATE ten.operator_access_request SET status = 'denied', decided_by = $2, decided_at = $3 WHERE id = $1", c, id, actor, now);
                    audit.Record("operator.access_deny", "operator_access", id.ToString(), new { status = "pending" }, new { status = "denied" });
                    break;
                case "revoke" when GrantWindow.IsActive(row.Status, row.Starts, row.Ends, now):
                    await Sql.ExecAsync(conn, session.Transaction,
                        "UPDATE ten.operator_access_request SET status = 'revoked', revoked_at = $3, ends_at = $3, decided_by = $2 WHERE id = $1", c, id, actor, now);
                    audit.Record("operator.access_revoke", "operator_access", id.ToString(), new { status = "approved" }, new { status = "revoked" });
                    outbox.Publish(new OperatorAccessRevoked(tenant.TenantId, id));
                    break;
                default:
                    throw new EpmsProblemException(409, "invalid_request_status");
            }
        }, ct);
        await platform.PlatformAsync(null, $"operator.access_{decision}", "operator_access", id.ToString(), tenant.TenantId, null,
            new { decided_by = actor, tenant = tenant.Tenant!.Slug }, ct);
        return (await ListAsync(ct)).First(x => x.Id == id);
    }
}

/// <summary>Grant check used by the kernel pipeline for every operator request into tenant data (docs/14 <c>IOperatorAccessGrant</c>).</summary>
public sealed class OperatorAccessGrant(DbSession session, IClock clock) : IOperatorAccessGrant
{
    public async Task<OperatorGrant?> ActiveGrantAsync(Guid tenantId, Guid operatorId, Guid requestId, CancellationToken ct)
    {
        var conn = await session.OpenAsync(ct);
        var now = clock.UtcNow;
        var rows = await Sql.ListAsync(conn, session.Transaction, """
            SELECT operator_name, status, starts_at, ends_at FROM ten.operator_access_request WHERE id = $1 AND tenant_id = $2 AND operator_id = $3
            """, r => (Name: r.GetString(0), Status: r.GetString(1), Starts: r.D(2), Ends: r.D(3)), ct, requestId, tenantId, operatorId);
        return rows.FirstOrDefault() is { Name: not null } g && GrantWindow.IsActive(g.Status, g.Starts, g.Ends, now)
            ? new OperatorGrant(requestId, tenantId, operatorId, g.Name, g.Ends!.Value) : null;
    }
}

/// <summary>Valkey records behind "Open tenant (read-only)": a 2-minute link, then a tenant-host session bound to one grant.</summary>
public static class OperatorGrantSessions
{
    public const string Cookie = "epms_opg";
    public sealed record Link(Guid RequestId, Guid OperatorId, Guid TenantId, string TenantSlug);
    public sealed record Session(Guid RequestId, Guid OperatorId, Guid TenantId, string TenantSlug, string Handle);
    public static string LinkKey(string token) => $"opg:link:{token}";
    public static string SessionKey(Guid id) => $"opg:session:{id}";
}

/// <summary>The operator's grant cookie becomes an operator claim on the tenant host (resolved and re-checked every request by the kernel).</summary>
public sealed class OperatorGrantIdentitySource(IConnectionMultiplexer redis) : IIdentitySource
{
    public async ValueTask<IdentityResult> ClaimAsync(HttpContext ctx, CancellationToken ct)
    {
        var cookie = ctx.Request.Cookies[OperatorGrantSessions.Cookie];
        if (string.IsNullOrEmpty(cookie) || !Guid.TryParse(cookie, out var sid)) return IdentityResult.None;
        var raw = await redis.GetDatabase().StringGetAsync(OperatorGrantSessions.SessionKey(sid));
        if (raw.IsNullOrEmpty) return ctx.Request.Path.StartsWithSegments("/api") ? IdentityResult.Refuse(403, "operator_access_required") : IdentityResult.None;
        var s = JsonSerializer.Deserialize<OperatorGrantSessions.Session>(raw.ToString())!;
        return new IdentityResult(new IdentityClaim(new PrincipalRef(PrincipalRefKind.Operator, $"{s.OperatorId}:{s.RequestId}:{s.Handle}"), s.TenantSlug, "operator"));
    }
}

/// <summary>
/// Kernel hook: an operator claim gets a read-only principal while its grant runs; otherwise null (403 operator_access_required), recorded in
/// both logs. The principal holds view keys only; the request guard refuses every write regardless.
/// </summary>
public sealed class OperatorPrincipalResolver(IOperatorAccessGrant grants, ITenantContext tenant, OperatorAudit audit, IHttpContextAccessor http,
    ILogger<OperatorPrincipalResolver> log)
    : IOperatorPrincipalResolver
{
    /// <summary>What an operator may read during a support session (TEN-09): published and draft documents, statuses, reports, audit.</summary>
    public const string RequestItem = "epms.operator_request";

    public static readonly IReadOnlyList<string> ReadOnlyKeys =
        ["doc.view_published", "doc.view_drafts", "att.view_status", "exc.view", "rpt.view", "review.view", "retention.view", "audit.view", KernelPermissions.SelfService];

    public async Task<ResolvedPrincipal?> ResolveAsync(PrincipalRef subject, CancellationToken ct)
    {
        var parts = subject.Value.Split(':');
        if (parts.Length != 3 || !Guid.TryParse(parts[0], out var opId) || !Guid.TryParse(parts[1], out var reqId)) return null;
        var handle = parts[2];
        var grant = await grants.ActiveGrantAsync(tenant.TenantId, opId, reqId, ct);
        if (grant is null)
        {
            try
            {
                var op = new OperatorPrincipal(opId, handle, handle, "", new HashSet<string>(), true, null, null);
                await audit.BothAsync(op, tenant.TenantId, "operator.access_refused", "operator_access", reqId.ToString(), new { reason = "no_active_grant" }, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning(e, "Could not audit a refused operator request"); }
            return null;
        }
        if (http.HttpContext is { } hc) hc.Items[RequestItem] = reqId;
        var perms = ReadOnlyKeys.ToDictionary(k => k, _ => (IReadOnlySet<string>)new HashSet<string> { Scope.All });
        return new ResolvedPrincipal("operator:" + handle, grant.OperatorName, grant.OperatorName, "active", false, perms, [], ["operator"],
            AuthSource: "operator", ActorType: ActorType.Operator);
    }
}

/// <summary>Operators are read-only inside a tenant (TEN-09): writes refused even with a grant; every read recorded with the request id.</summary>
public sealed class OperatorReadOnlyGuard(IUnitOfWork uow, IAuditWriter audit, ICurrentUser user, ILogger<OperatorReadOnlyGuard> log) : IRequestGuard
{
    public async ValueTask<(int Status, string Code)?> CheckAsync(HttpContext ctx, ICurrentUser _, CancellationToken ct)
    {
        if (user.ActorType != ActorType.Operator) return null;
        var path = ctx.Request.Path.Value ?? "";
        var read = HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method) || HttpMethods.IsOptions(ctx.Request.Method);
        var requestId = ctx.Items[OperatorPrincipalResolver.RequestItem]?.ToString();
        if (!path.StartsWith("/api/", StringComparison.Ordinal)) return read || path.StartsWith("/bff/logout", StringComparison.Ordinal) ? null : (403, "operator_read_only");
        try
        {
            await uow.ExecuteAsync(_ =>
            {
                audit.Record(read ? "operator.read" : "operator.write_refused", "api_resource", path.Length > 300 ? path[..300] : path,
                    after: new { method = ctx.Request.Method, request_id = requestId });
                return Task.CompletedTask;
            }, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning(e, "Could not record an operator read"); }
        return read ? null : (403, "operator_read_only");
    }
}

/// <summary>Approved windows that ended become "expired" (audited in both logs; no event, per docs/14).</summary>
public sealed class AccessExpiryJob(DbSession session, IUnitOfWork uow, ITenantContext tenant, IAuditWriter audit, IClock clock, OperatorAudit platform) : ITenantJob
{
    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var expired = await uow.ExecuteAsync(async c =>
        {
            var conn = await session.OpenAsync(c);
            var ids = await Sql.ListAsync(conn, session.Transaction, """
                UPDATE ten.operator_access_request SET status = 'expired' WHERE tenant_id = $1 AND status = 'approved' AND ends_at <= $2 RETURNING id
                """, r => r.GetGuid(0), c, tenant.TenantId, clock.UtcNow);
            foreach (var id in ids) audit.Record("operator.access_expired", "operator_access", id.ToString(), after: new { status = "expired" });
            return ids;
        }, ct);
        foreach (var id in expired)
            await platform.PlatformAsync(null, "operator.access_expired", "operator_access", id.ToString(), tenant.TenantId, null, null, ct);
    }
}
