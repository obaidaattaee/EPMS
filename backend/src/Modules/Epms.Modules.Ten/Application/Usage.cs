using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Flags;
using Epms.Kernel.Notifications;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Ten.Contracts;
using Epms.Modules.Ten.Domain;
using Epms.Modules.Ten.Infrastructure;

namespace Epms.Modules.Ten.Application;

public sealed record PlanLimits(Guid PlanId, string Code, long? Users, long? StorageBytes, long? AiTokens, long? Documents);

/// <summary>The current tenant's plan limits (tenant plane; plans are readable by every tenant).</summary>
public sealed class PlanReader(DbSession session, ITenantContext tenant)
{
    private PlanLimits? _cache;

    public async Task<PlanLimits?> LimitsAsync(CancellationToken ct)
    {
        if (_cache is not null) return _cache;
        var conn = await session.OpenAsync(ct);
        var rows = await Sql.ListAsync(conn, session.Transaction, """
            SELECT p.id, p.code, p.user_limit, p.storage_gb, p.ai_tokens_month FROM ten.tenant_profile pr JOIN ten.plan p ON p.id = pr.plan_id WHERE pr.tenant_id = $1
            """, r => new PlanLimits(r.GetGuid(0), r.GetString(1), r.L(2), r.L(3) is { } gb ? gb * 1024L * 1024 * 1024 : null, r.L(4), null), ct, tenant.TenantId);
        return _cache = rows.FirstOrDefault();
    }

    public static long? LimitOf(PlanLimits? p, string kind) => p is null ? null : kind switch
    {
        QuotaKinds.Users => p.Users,
        QuotaKinds.Storage => p.StorageBytes,
        QuotaKinds.AiTokens => p.AiTokens,
        _ => p.Documents,
    };
}

/// <summary>docs/14 <c>IPlanEntitlements</c> for the current tenant. Creates past a used-up quota are refused with 402 (TEN-05).</summary>
public sealed class PlanEntitlements(PlanReader plans, IFeatureFlags flags, UsageReader usage) : IPlanEntitlements
{
    public Task<bool> IsEnabledAsync(string feature, CancellationToken ct = default) => flags.IsEnabledAsync(feature, ct);

    public async Task<long?> LimitAsync(string quotaKind, CancellationToken ct = default) => PlanReader.LimitOf(await plans.LimitsAsync(ct), quotaKind);

    public async Task CheckCanCreateAsync(string quotaKind, long adding = 1, CancellationToken ct = default)
    {
        var limit = await LimitAsync(quotaKind, ct);
        if (limit is null) return;
        var live = await usage.LiveAsync(ct);
        var used = quotaKind switch
        {
            QuotaKinds.Users => live.Users,
            QuotaKinds.Storage => live.StorageBytes,
            QuotaKinds.AiTokens => live.AiTokens,
            _ => live.Documents,
        };
        if (QuotaMath.Blocks(used, limit, adding)) throw new QuotaExceededException(quotaKind);
    }
}

/// <summary>TEN-10 snapshots and TEN-05 threshold alerts for the current tenant.</summary>
public sealed class QuotaService(DbSession session, ITenantContext tenant, UsageReader usage, PlanReader plans, IClock clock, IUnitOfWork uow,
    IOutbox outbox, INotifier notifier, IUserDirectory users)
{
    /// <summary>Today's snapshot, written once per day and refreshed on re-runs (one row per tenant and day, SDC-07).</summary>
    public async Task<(DateOnly Day, long Users, long Documents, long StorageBytes, long AiTokens)> SnapshotAsync(CancellationToken ct)
    {
        var live = await usage.LiveAsync(ct);
        var day = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        await uow.ExecuteAsync(async c =>
        {
            var conn = await session.OpenAsync(c);
            await Sql.ExecAsync(conn, session.Transaction, """
                INSERT INTO ten.usage_snapshot (tenant_id, day, active_users, documents, storage_bytes, ai_tokens) VALUES ($1, $2, $3, $4, $5, $6)
                ON CONFLICT (tenant_id, day) DO UPDATE SET active_users = EXCLUDED.active_users, documents = EXCLUDED.documents,
                    storage_bytes = EXCLUDED.storage_bytes, ai_tokens = EXCLUDED.ai_tokens
                """, c, tenant.TenantId, day, (int)live.Users, (int)live.Documents, live.StorageBytes, live.AiTokens);
        }, ct);
        return (day, live.Users, live.Documents, live.StorageBytes, live.AiTokens);
    }

    public async Task<IReadOnlyList<QuotaUse>> UsesAsync(CancellationToken ct)
    {
        var live = await usage.LiveAsync(ct);
        var limits = await plans.LimitsAsync(ct);
        return
        [
            new(QuotaKinds.Users, live.Users, PlanReader.LimitOf(limits, QuotaKinds.Users)),
            new(QuotaKinds.Storage, live.StorageBytes, PlanReader.LimitOf(limits, QuotaKinds.Storage)),
            new(QuotaKinds.AiTokens, live.AiTokens, PlanReader.LimitOf(limits, QuotaKinds.AiTokens)),
            new(QuotaKinds.Documents, live.Documents, PlanReader.LimitOf(limits, QuotaKinds.Documents)),
        ];
    }

    /// <summary>Raises each reached threshold once (open alert = no repeat), clears ones no longer reached, and tells the admins.</summary>
    public Task EvaluateAsync(CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        var uses = await UsesAsync(c);
        var conn = await session.OpenAsync(c);
        var open = await Sql.ListAsync(conn, session.Transaction, "SELECT kind, threshold FROM ten.quota_alert WHERE tenant_id = $1 AND cleared_at IS NULL",
            r => (r.GetString(0), r.GetInt32(1)), c, tenant.TenantId);
        List<Guid>? admins = null;
        foreach (var use in uses)
        {
            var (raise, clear) = QuotaMath.Diff(use, open.Where(o => o.Item1 == use.Kind).Select(o => o.Item2).ToList());
            foreach (var t in clear)
                await Sql.ExecAsync(conn, session.Transaction, "UPDATE ten.quota_alert SET cleared_at = $4 WHERE tenant_id = $1 AND kind = $2 AND threshold = $3 AND cleared_at IS NULL",
                    c, tenant.TenantId, use.Kind, t, clock.UtcNow);
            foreach (var t in raise)
            {
                var alertId = Guid.CreateVersion7();
                var inserted = await Sql.ExecAsync(conn, session.Transaction, """
                    INSERT INTO ten.quota_alert (id, tenant_id, kind, threshold, pct, raised_at) VALUES ($1, $2, $3, $4, $5, $6) ON CONFLICT DO NOTHING
                    """, c, alertId, tenant.TenantId, use.Kind, t, use.Pct, clock.UtcNow);
                if (inserted == 0) continue;
                outbox.Publish(new QuotaThresholdReached(tenant.TenantId, use.Kind, t));
                admins ??= (await users.ListByPermissionAsync(TenPermissions.ConfigOrg, c)).Where(u => u.Status == "active").Select(u => u.Id).ToList();
                if (admins.Count > 0)
                    await notifier.RaiseAsync(new NotificationRequest("quota.threshold", admins, new NotificationObject("subscription", use.Kind),
                        new Dictionary<string, string> { ["quota.kind"] = use.Kind, ["pct"] = t.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                        $"quota:{use.Kind}:{t}:{alertId}"), c);
            }
        }
    }, ct);
}

/// <summary>Daily usage snapshot and threshold check per tenant (TEN-05/10). Re-runs the same day update one row.</summary>
public sealed class UsageSnapshotJob(QuotaService quotas) : ITenantJob
{
    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        await quotas.SnapshotAsync(ct);
        await quotas.EvaluateAsync(ct);
    }
}
