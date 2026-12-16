using System.Net;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Flags;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Ten.Domain;
using Epms.Modules.Ten.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Epms.Modules.Ten.Application;

/// <summary>Runs work inside one tenant's scope from the operator plane, as the operator (tenant audit rows read actor_type = operator).</summary>
public sealed class TenantScopes(ITenantScopeFactory scopes)
{
    public async Task<T> RunAsync<T>(Guid tenantId, OperatorPrincipal? op, Func<IServiceProvider, CancellationToken, Task<T>> work, CancellationToken ct)
    {
        await using var scope = await scopes.CreateAsync(tenantId, op is null ? "ten" : op.ActorId, ct);
        var sp = scope.ServiceProvider;
        if (op is not null)
            sp.GetRequiredService<CurrentUser>().SignIn(op.ActorId, op.Name, null, new Dictionary<string, IReadOnlySet<string>>(), [], ActorType.Operator);
        return await work(sp, ct);
    }

    public Task RunAsync(Guid tenantId, OperatorPrincipal? op, Func<IServiceProvider, CancellationToken, Task> work, CancellationToken ct) =>
        RunAsync<bool>(tenantId, op, async (sp, c) => { await work(sp, c); return true; }, ct);
}

/// <summary>Writes one operator action to the platform log and, when it concerns a tenant, mirrors it into that tenant's own log (SDC-03, TEN-09).</summary>
public sealed class OperatorAudit(PlatformDb db, PlatformAudit audit, TenantScopes scopes, IClock clock, IHttpContextAccessor http)
{
    public async Task PlatformAsync(OperatorPrincipal? op, string action, string objectType, string objectId, Guid? tenantId, object? before, object? after,
        CancellationToken ct, NpgsqlConnection? conn = null, NpgsqlTransaction? tx = null)
    {
        var ip = http.HttpContext?.Connection.RemoteIpAddress;
        if (conn is not null && tx is not null)
        {
            await audit.RecordAsync(conn, tx, op?.ActorId ?? "system:ten", op is null ? "system" : "operator", action, objectType, objectId, tenantId, before, after, ip, clock.UtcNow, ct);
            return;
        }
        await db.InTransactionAsync(async (c, t) =>
        {
            await audit.RecordAsync(c, t, op?.ActorId ?? "system:ten", op is null ? "system" : "operator", action, objectType, objectId, tenantId, before, after, ip, clock.UtcNow, ct);
            return true;
        }, ct);
    }

    /// <summary>Platform row + tenant mirror (actor_type = operator) for actions on tenant data access.</summary>
    public async Task BothAsync(OperatorPrincipal op, Guid tenantId, string action, string objectType, string objectId, object? after, CancellationToken ct)
    {
        await PlatformAsync(op, action, objectType, objectId, tenantId, null, after, ct);
        await scopes.RunAsync(tenantId, op, async (sp, c) =>
        {
            var uow = sp.GetRequiredService<IUnitOfWork>();
            var a = sp.GetRequiredService<IAuditWriter>();
            await uow.ExecuteAsync(_ => { a.Record(action, objectType, objectId, after: after); return Task.CompletedTask; }, c);
        }, ct);
    }

    public IPAddress? Ip => http.HttpContext?.Connection.RemoteIpAddress;
}

/// <summary>Plan + override flags written to kernel.feature_flag in the tenant's scope (TEN-04): plan keys only, other flags untouched.</summary>
public sealed class FlagWriter(DbSession session, IUnitOfWork uow)
{
    public async Task<IReadOnlyList<FeatureResolution.Flag>> ResolveAsync(Guid tenantId, CancellationToken ct)
    {
        var conn = await session.OpenAsync(ct);
        var plan = await Sql.ListAsync(conn, session.Transaction, """
            SELECT f.feature_key, f.enabled FROM ten.tenant_profile p JOIN ten.plan_feature f ON f.plan_id = p.plan_id WHERE p.tenant_id = $1
            """, r => (r.GetString(0), r.GetBoolean(1)), ct, tenantId);
        var overrides = await Sql.ListAsync(conn, session.Transaction,
            "SELECT feature_key, enabled, reason FROM ten.tenant_feature_override WHERE tenant_id = $1", r => (r.GetString(0), r.GetBoolean(1), r.GetString(2)), ct, tenantId);
        return FeatureResolution.Resolve(plan.ToDictionary(x => x.Item1, x => x.Item2), overrides.ToDictionary(x => x.Item1, x => (x.Item2, x.Item3)));
    }

    /// <summary>Writes the resolved flags; returns the keys whose value changed.</summary>
    public Task<IReadOnlyList<FeatureResolution.Flag>> ApplyAsync(Guid tenantId, CancellationToken ct) => uow.ExecuteAsync<IReadOnlyList<FeatureResolution.Flag>>(async c =>
    {
        var flags = await ResolveAsync(tenantId, c);
        var conn = await session.OpenAsync(c);
        var current = (await Sql.ListAsync(conn, session.Transaction, "SELECT key, enabled FROM kernel.feature_flag", r => (r.GetString(0), r.GetBoolean(1)), c))
            .ToDictionary(x => x.Item1, x => x.Item2);
        var changed = new List<FeatureResolution.Flag>();
        foreach (var f in flags)
        {
            if (current.TryGetValue(f.Key, out var was) && was == f.Enabled) continue;
            await Sql.ExecAsync(conn, session.Transaction, """
                INSERT INTO kernel.feature_flag (tenant_id, key, enabled, source, updated_at) VALUES ($1, $2, $3, $4, now())
                ON CONFLICT (tenant_id, key) DO UPDATE SET enabled = EXCLUDED.enabled, source = EXCLUDED.source, updated_at = now()
                """, c, tenantId, f.Key, f.Enabled, f.Overridden || f.Reason is not null ? "override" : "plan");
            changed.Add(f);
        }
        return changed;
    }, ct);
}

/// <summary>Live usage of the current tenant (TEN-10) through other modules' contracts and the kernel file table.</summary>
/// <remarks>Resolved lazily: the document service itself checks the quota on create, so a constructor dependency would be circular.</remarks>
public sealed class UsageReader(DbSession session, IServiceProvider sp)
{
    public async Task<(long Users, long Documents, long StorageBytes, long AiTokens)> LiveAsync(CancellationToken ct)
    {
        var active = (await sp.GetRequiredService<Epms.Modules.Iam.Contracts.IUserDirectory>().CountsAsync(ct)).Active;
        var docs = (await sp.GetRequiredService<Epms.Modules.Lib.Contracts.IDocumentCatalogue>().ListIdsAsync(ct)).Count;
        var conn = await session.OpenAsync(ct);
        var bytes = await Sql.ScalarLongAsync(conn, session.Transaction, "SELECT coalesce(sum(size), 0) FROM kernel.file_object WHERE status <> 'rejected'", ct);
        // AI tokens come from IAiUsage (M22); until then nothing is metered.
        return (active, docs, bytes, 0);
    }
}

public static class TenantTime
{
    public static string ZoneFor(string region) => region switch { "uae" => "Asia/Dubai", "eu" => "Europe/Berlin", _ => "Asia/Riyadh" };
}

public static class Validation
{
    public static void Require(Dictionary<string, string[]> errors)
    {
        if (errors.Count > 0) throw new ValidationFailedException(errors);
    }

    public static bool Email(string? v) => !string.IsNullOrWhiteSpace(v) && v.Length <= 254 && System.Net.Mail.MailAddress.TryCreate(v.Trim(), out var a) && a.Address == v.Trim();

    public static void Text(Dictionary<string, string[]> errors, string field, string? v, int min, int max)
    {
        if (string.IsNullOrWhiteSpace(v) || v.Trim().Length < min || v.Trim().Length > max) errors[field] = [$"{min}-{max} characters"];
    }
}

/// <summary>Where a tenant's web app lives (subdomain or verified custom domain).</summary>
public sealed class TenantUrls(IOptions<TenOptions> options, Microsoft.Extensions.Configuration.IConfiguration config)
{
    public string Web(string slug) => (options.Value.TenantWebUrl ?? config["Notifications:WebUrl"] ?? "http://{tenant}.localhost:5173")
        .Replace("{tenant}", slug, StringComparison.Ordinal).TrimEnd('/');

    public string Host(string slug) => $"{slug}.{options.Value.PublicDomain}";
}
