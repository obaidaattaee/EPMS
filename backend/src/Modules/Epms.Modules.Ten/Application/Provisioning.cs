using Epms.Kernel;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Modules;
using Epms.Kernel.Search;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Ten.Contracts;
using Epms.Modules.Ten.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenSearch.Client;

namespace Epms.Modules.Ten.Application;

public static class Provisioning
{
    public static readonly IReadOnlyList<string> Steps = ["kms", "database", "identity", "search", "invitation"];
}

/// <summary>
/// TEN-01 provisioning saga, in the new tenant's scope: per-tenant key (KMS/OpenBao in production, the wrapped key ring here) → database
/// (shared: RLS rows; dedicated: the schema-instance named by the Helm values) → identity (module baselines, invited first admin with the
/// organization-admin template) → search index → invitation e-mail. A failed required step compensates (the key is shredded) and leaves the
/// tenant in "provisioning" for a retry; the search index is optional (search falls back to Postgres).
/// </summary>
public sealed class ProvisionTenantJob(IServiceProvider sp, ITenantContext tenant, PlatformDb db, OperatorAudit audit, DbSession session,
    IUnitOfWork uow, IOptions<KernelOptions> kernel, ITenantDirectoryReader directory, ILogger<ProvisionTenantJob> log) : ITenantJob
{
    public sealed record Args(string AdminEmail, string? AdminName, string Operator, string PlanCode);

    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var args = context.ArgsAs<Args>()!;
        var t = tenant.Tenant!;
        if (t.Status != TenantStatuses.Provisioning) return;
        var id = t.Id;

        async Task Mark(string step, string status, string? error = null)
        {
            await using var conn = await db.OpenAsync(ct);
            await Sql.ExecAsync(conn, null, "UPDATE ten.provisioning_step SET status = $3, error = $4, updated_at = now() WHERE tenant_id = $1 AND step = $2",
                ct, id, step, status, error);
        }

        Guid keyId = default;
        try
        {
            // 1. Per-tenant data key, wrapped by the in-region master key (SDC-17).
            keyId = await uow.ExecuteAsync(async c => (await sp.GetRequiredService<ITenantKeyring>().CurrentAsync(c)).KeyId, ct);
            await SetProfileAsync("kms_key_ref", $"{t.Region}:{keyId}", ct);
            await Mark("kms", "done");

            // 2. Database: shared tenants live in the shared database behind RLS; dedicated ones get the instance the Helm values name.
            await SetProfileAsync("dedicated_database", t.Edition == "dedicated" ? $"epms_t_{t.Slug.Replace('-', '_')}" : null, ct);
            await Mark("database", "done");

            // 3. Identity: module baselines (roles, templates, settings; no dev identities for a provisioning tenant) and the first admin.
            foreach (var m in sp.GetRequiredService<IReadOnlyList<IModule>>()) await m.SeedAsync(sp, t, ct);
            var templates = sp.GetRequiredService<RoleTemplates>();
            // The organization-admin template is the one granting organization setup and operator-access approval (permissions, not names).
            var adminTemplate = templates.Templates.Where(x => x.Value.ContainsKey(TenPermissions.ConfigOrg) && x.Value.ContainsKey(TenPermissions.OperatorAccessApprove))
                .OrderByDescending(x => x.Value.Count).Select(x => x.Key).First();
            var name = args.AdminName ?? args.AdminEmail.Split('@')[0];
            var adminId = await uow.ExecuteAsync(async c => (await sp.GetRequiredService<IUserProvisioning>().UpsertAsync(new ProvisionedUser(args.AdminEmail, name,
                null, null, null, null, null, null, null, null, UserEmploymentTypes.Of(UserEmployment.Employee), "local", [adminTemplate]), c)).UserId, ct);
            await Mark("identity", "done");

            // 4. Search: the tenant's index prefix exists from day one.
            try
            {
                var client = sp.GetRequiredService<IOpenSearchClient>();
                var index = SearchIndexNames.For(kernel.Value.Search.IndexPrefix, id, "ten");
                var exists = await client.Indices.ExistsAsync(index, ct: ct);
                if (!exists.Exists) await client.Indices.CreateAsync(index, ct: ct);
                await SetProfileAsync("search_prefix", SearchIndexNames.For(kernel.Value.Search.IndexPrefix, id, "*"), ct);
                await Mark("search", "done");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning("Search index for a new tenant not created: {Message}", e.Message);
                await Mark("search", "failed", "search_unavailable");
            }

            // 5. Go live, then send the invitation (the link must work when it arrives).
            await using (var conn = await db.OpenAsync(ct))
            {
                await Sql.ExecAsync(conn, null, "UPDATE kernel.tenant SET status = 'active' WHERE id = $1 AND status = 'provisioning'", ct, id);
            }
            directory.Invalidate();
            await sp.GetRequiredService<FlagWriter>().ApplyAsync(id, ct);
            await uow.ExecuteAsync(async c =>
            {
                await sp.GetRequiredService<IUserProvisioning>().SendInvitationAsync(adminId, c);
                sp.GetRequiredService<IAuditWriter>().Record("tenant.created", "tenant", id.ToString(), after: new { t.Slug, t.Region, t.Edition, plan = args.PlanCode });
                sp.GetRequiredService<IOutbox>().Publish(new TenantCreated(id, t.Slug, t.Region, t.Edition, args.PlanCode));
            }, ct);
            await Mark("invitation", "done");
            await audit.PlatformAsync(null, "tenant.provisioned", "tenant", id.ToString(), id, null, new { by = args.Operator }, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogError(e, "Provisioning failed for a tenant");
            await using var conn = await db.OpenAsync(ct);
            var failed = (await Sql.ListAsync(conn, null, "SELECT step FROM ten.provisioning_step WHERE tenant_id = $1 AND status = 'pending' ORDER BY array_position($2, step)",
                r => r.GetString(0), ct, id, Provisioning.Steps.ToArray())).FirstOrDefault() ?? "identity";
            await Mark(failed, "failed", e.GetType().Name);
            // Compensation: the tenant never went live; shred its key so nothing written so far stays readable.
            if (keyId != default)
            {
                var c2 = await session.OpenAsync(ct);
                await using var del = new Npgsql.NpgsqlCommand("DELETE FROM kernel.tenant_key WHERE tenant_id = $1", c2);
                del.Parameters.Add(new Npgsql.NpgsqlParameter { Value = id });
                await del.ExecuteNonQueryAsync(ct);
                await Mark("kms", "failed", "compensated");
            }
            await audit.PlatformAsync(null, "tenant.provisioning_failed", "tenant", id.ToString(), id, null, new { step = failed, error = e.GetType().Name }, ct);
        }
    }

    private async Task SetProfileAsync(string column, string? value, CancellationToken ct)
    {
        string[] allowed = ["kms_key_ref", "dedicated_database", "search_prefix"];
        if (!allowed.Contains(column)) throw new ArgumentOutOfRangeException(nameof(column));
        await using var conn = await db.OpenAsync(ct);
        await Sql.ExecAsync(conn, null, $"UPDATE ten.tenant_profile SET {column} = $2 WHERE tenant_id = $1", ct, tenant.TenantId, value);
    }
}
