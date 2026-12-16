using System.Text;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Imports;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Ten.Contracts;
using Epms.Modules.Ten.Domain;
using Epms.Modules.Ten.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Epms.Modules.Ten.Application;

public sealed record TenantRow(Guid Id, string Slug, string Host, string NameEn, string NameAr, string Region, string Edition, Guid? PlanId,
    string? PlanCode, string? PlanNameEn, string? PlanNameAr, string Status, long ActiveUsers, long Documents, long StorageBytes, long AiTokens,
    double Health, DateTimeOffset CreatedAt);

public sealed record TenantDetailTenant(Guid Id, string Slug, string Host, string NameEn, string NameAr, string Region, string Edition, Guid? PlanId,
    string? PlanCode, string? PlanNameEn, string? PlanNameAr, string Status, long ActiveUsers, long Documents, long StorageBytes, long AiTokens,
    double Health, DateTimeOffset CreatedAt, string? LegalEntity, string? PrimaryContactEmail, string Subdomain, string? CustomDomain,
    string? CustomDomainStatus, string DefaultLanguage, IReadOnlyList<string> Languages, DateTimeOffset? TrialEndsAt);

public sealed record TenantKpis(long ActiveUsers, long Documents, long StorageBytes, long AiTokensMonth, IReadOnlyList<long> ActiveUsersTrend);
public sealed record DayUsers(string Day, long Users);
public sealed record FeatureState(string Key, bool Enabled, bool PlanEnabled, bool Overridden, string? Reason);
public sealed record TerminationStep(string Key, string Status);
public sealed record TerminationState(string Status, DateTimeOffset RequestedAt, int RetentionDays, DateTimeOffset? PurgeAfter, bool LegalHold,
    bool ExportReady, bool CertificateReady, DateTimeOffset? PurgedAt, IReadOnlyList<TerminationStep> Steps);
public sealed record RegionMigrationDto(Guid Id, string FromRegion, string ToRegion, string Reason, string RequestedBy, string? ApprovedBy, string Status,
    DateTimeOffset RequestedAt);
public sealed record TenantDetail(TenantDetailTenant Tenant, TenantKpis Kpis, IReadOnlyList<DayUsers> Dau, IReadOnlyList<FeatureState> Features,
    TerminationState? Termination, IReadOnlyList<RegionMigrationDto> RegionMigrations);

public sealed record NameCount(string Key, long Count);
public sealed record RegionUsers(string Region, long Users);
public sealed record EditionTenants(string Edition, long Tenants);
public sealed record MonthUsers(string Month, long Users);
public sealed record PlatformStats(long Tenants, long Users, double Uptime30d, long AiTokensMonth, IReadOnlyList<RegionUsers> UsersByRegion,
    IReadOnlyList<EditionTenants> TenantsByEdition, IReadOnlyList<MonthUsers> PlatformUsers);
public sealed record SubdomainAvailability(string Name, bool Available, string? Reason);

public sealed record CreateTenantRequest(string? NameEn, string? NameAr, string? LegalEntity, string? PrimaryContactEmail, string? DefaultLanguage,
    string? Region, string? Edition, Guid? PlanId, string? Subdomain, string? AdminEmail, string? AdminName);
public sealed record ProvisioningStepDto(string Key, string Status);
public sealed record ProvisioningDto(Guid TenantId, string Status, IReadOnlyList<ProvisioningStepDto> Steps);
public sealed record ChangePlanRequest(Guid? PlanId);
public sealed record FeatureOverrideRequest(bool Enabled, string? Reason);
public sealed record ReasonRequest(string? Reason);
public sealed record TerminateRequest(string? ConfirmName);
public sealed record RegionMigrationRequest(string? ToRegion, string? Reason);

internal sealed record TenantCursor(string Name, Guid Id);

/// <summary>Operator-plane tenant queries (metadata and usage only — never tenant content, SDC-01).</summary>
public sealed class TenantQueries(PlatformDb db, TenantUrls urls, IClock clock)
{
    private const string RowSql = """
        SELECT t.id, t.slug, t.name_en, t.name_ar, t.region, t.edition, t.status, t.created_at,
               p.id, p.code, p.name_en, p.name_ar,
               coalesce(u.active_users, 0), coalesce(u.documents, 0), coalesce(u.storage_bytes, 0), coalesce(u.ai_tokens, 0)
        FROM kernel.tenant t
        LEFT JOIN ten.tenant_profile pr ON pr.tenant_id = t.id
        LEFT JOIN ten.plan p ON p.id = pr.plan_id
        LEFT JOIN LATERAL (SELECT s.active_users, s.documents, s.storage_bytes, s.ai_tokens FROM ten.usage_snapshot s
                           WHERE s.tenant_id = t.id ORDER BY s.day DESC LIMIT 1) u ON true
        """;

    private TenantRow Map(NpgsqlDataReader r, double uptime)
    {
        var status = r.GetString(6);
        return new TenantRow(r.GetGuid(0), r.GetString(1), urls.Host(r.GetString(1)), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5),
            r.G(8), r.S(9), r.S(10), r.S(11), status, r.GetInt64(12), r.GetInt64(13), r.GetInt64(14), r.GetInt64(15),
            TenantStatuses.Usable(status) ? uptime : 0, r.GetFieldValue<DateTimeOffset>(7));
    }

    public async Task<double> UptimeAsync(NpgsqlConnection conn, int days, CancellationToken ct)
    {
        await using var cmd = Sql.Cmd(conn, null, "SELECT avg(uptime_pct)::float8 FROM ten.service_day WHERE service = 'web' AND day > $1",
            DateOnly.FromDateTime(clock.UtcNow.UtcDateTime).AddDays(-days));
        var v = await cmd.ExecuteScalarAsync(ct);
        return v is double d ? Math.Round(d, 2) : 100;
    }

    public async Task<Page<TenantRow>> ListAsync(string? q, string? region, string? edition, string? status, string? cursor, int? limit, CancellationToken ct)
    {
        var take = Cursor.Limit(limit);
        var after = Cursor.Decode<TenantCursor>(cursor);
        await using var conn = await db.OpenAsync(ct);
        var uptime = await UptimeAsync(conn, 30, ct);
        var where = """
             WHERE t.status <> 'purged'
               AND ($1::text IS NULL OR t.name_en ILIKE '%' || $1 || '%' OR t.name_ar ILIKE '%' || $1 || '%' OR t.slug ILIKE '%' || $1 || '%')
               AND ($2::text IS NULL OR t.region = $2) AND ($3::text IS NULL OR t.edition = $3) AND ($4::text IS NULL OR t.status = $4)
            """;
        var like = string.IsNullOrWhiteSpace(q) ? null : q.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        var total = await Sql.ScalarLongAsync(conn, null, $"SELECT count(*) FROM kernel.tenant t {where}", ct, like, Blank(region), Blank(edition), Blank(status));
        var rows = await Sql.ListAsync(conn, null, $"""
            {RowSql} {where}
              AND ($5::text IS NULL OR (lower(t.name_en), t.id) > ($5, $6::uuid))
            ORDER BY lower(t.name_en), t.id LIMIT $7
            """, r => Map(r, uptime), ct, like, Blank(region), Blank(edition), Blank(status), after?.Name, after is null ? Sql.Null(NpgsqlTypes.NpgsqlDbType.Uuid) : after.Id, take + 1);
        var next = rows.Count > take ? Cursor.Encode(new TenantCursor(rows[take - 1].NameEn.ToLowerInvariant(), rows[take - 1].Id)) : null;
        return new Page<TenantRow>(rows.Take(take).ToList(), next, total);
    }

    private static string? Blank(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

    /// <summary>Monthly usage per tenant for billing (TEN-10), formula-safe CSV.</summary>
    public async Task<string> UsageCsvAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var rows = await Sql.ListAsync(conn, null, """
            SELECT t.slug, t.name_en, t.region, t.edition, coalesce(p.code, ''), to_char(s.day, 'YYYY-MM') AS month,
                   max(s.active_users), max(s.documents), max(s.storage_bytes), max(s.ai_tokens)
            FROM ten.usage_snapshot s
            JOIN kernel.tenant t ON t.id = s.tenant_id
            LEFT JOIN ten.tenant_profile pr ON pr.tenant_id = t.id
            LEFT JOIN ten.plan p ON p.id = pr.plan_id
            WHERE t.status <> 'purged' AND s.day > $1
            GROUP BY 1, 2, 3, 4, 5, 6 ORDER BY 1, 6
            """, r => string.Join(',', CellSafety.Csv(r.GetString(0)), CellSafety.Csv(r.GetString(1)), r.GetString(2), r.GetString(3), r.GetString(4),
                r.GetString(5), r.GetInt32(6), r.GetInt32(7), r.GetInt64(8), r.GetInt64(9)), ct,
            DateOnly.FromDateTime(clock.UtcNow.UtcDateTime).AddMonths(-12));
        var sb = new StringBuilder("tenant,name,region,edition,plan,month,active_users,documents,storage_bytes,ai_tokens\n");
        foreach (var l in rows) sb.Append(l).Append('\n');
        return sb.ToString();
    }

    public async Task<PlatformStats> StatsAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var uptime = await UptimeAsync(conn, 30, ct);
        var latest = """
            FROM kernel.tenant t LEFT JOIN LATERAL (SELECT s.active_users, s.ai_tokens FROM ten.usage_snapshot s WHERE s.tenant_id = t.id
                ORDER BY s.day DESC LIMIT 1) u ON true WHERE t.status <> 'purged'
            """;
        var tenants = await Sql.ScalarLongAsync(conn, null, "SELECT count(*) FROM kernel.tenant WHERE status <> 'purged'", ct);
        var users = await Sql.ScalarLongAsync(conn, null, $"SELECT coalesce(sum(u.active_users), 0) {latest}", ct);
        var ai = await Sql.ScalarLongAsync(conn, null, $"SELECT coalesce(sum(u.ai_tokens), 0) {latest}", ct);
        var byRegion = await Sql.ListAsync(conn, null, $"SELECT t.region, coalesce(sum(u.active_users), 0) {latest} GROUP BY t.region ORDER BY 2 DESC",
            r => new RegionUsers(r.GetString(0), r.GetInt64(1)), ct);
        var byEdition = await Sql.ListAsync(conn, null, "SELECT edition, count(*) FROM kernel.tenant WHERE status <> 'purged' GROUP BY edition ORDER BY edition",
            r => new EditionTenants(r.GetString(0), r.GetInt64(1)), ct);
        var since = new DateOnly(clock.UtcNow.Year, clock.UtcNow.Month, 1).AddMonths(-11);
        var monthly = (await Sql.ListAsync(conn, null, """
            SELECT m, sum(users)::bigint FROM (
                SELECT to_char(s.day, 'YYYY-MM') AS m, s.tenant_id, max(s.active_users) AS users FROM ten.usage_snapshot s
                JOIN kernel.tenant t ON t.id = s.tenant_id AND t.status <> 'purged' WHERE s.day >= $1 GROUP BY 1, 2) x
            GROUP BY m ORDER BY m
            """, r => new MonthUsers(r.GetString(0), r.GetInt64(1)), ct, since)).ToDictionary(m => m.Month, m => m.Users);
        var months = Enumerable.Range(0, 12).Select(i => since.AddMonths(i).ToString("yyyy-MM")).Select(m => new MonthUsers(m, monthly.GetValueOrDefault(m))).ToList();
        return new PlatformStats(tenants, users, uptime, ai, byRegion, byEdition, months);
    }

    public async Task<SubdomainAvailability> AvailabilityAsync(string name, CancellationToken ct)
    {
        var reason = SubdomainRules.Check(name);
        if (reason is not null) return new SubdomainAvailability(name, false, reason);
        await using var conn = await db.OpenAsync(ct);
        var taken = await Sql.ScalarLongAsync(conn, null,
            "SELECT (SELECT count(*) FROM kernel.tenant WHERE slug = $1) + (SELECT count(*) FROM ten.tenant_profile WHERE subdomain = $1)", ct, name);
        return new SubdomainAvailability(name, taken == 0, taken == 0 ? null : "taken");
    }

    public async Task<TenantDetail> DetailAsync(Guid id, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var uptime = await UptimeAsync(conn, 30, ct);
        var row = (await Sql.ListAsync(conn, null, $"{RowSql} WHERE t.id = $1", r => Map(r, uptime), ct, id)).FirstOrDefault() ?? throw new NotFoundException();
        var profile = (await Sql.ListAsync(conn, null, """
            SELECT p.legal_entity, p.primary_contact_email, p.subdomain, p.custom_domain, p.custom_domain_status, t.default_language, p.languages, p.trial_ends_at
            FROM kernel.tenant t LEFT JOIN ten.tenant_profile p ON p.tenant_id = t.id WHERE t.id = $1
            """, r => (Legal: r.S(0), Contact: r.S(1), Sub: r.S(2), Custom: r.S(3), CustomStatus: r.S(4), Lang: r.GetString(5),
                Langs: r.IsDBNull(6) ? new[] { "en", "ar" } : r.GetFieldValue<string[]>(6), Trial: r.D(7)), ct, id)).First();
        var tenant = new TenantDetailTenant(row.Id, row.Slug, row.Host, row.NameEn, row.NameAr, row.Region, row.Edition, row.PlanId, row.PlanCode,
            row.PlanNameEn, row.PlanNameAr, row.Status, row.ActiveUsers, row.Documents, row.StorageBytes, row.AiTokens, row.Health, row.CreatedAt,
            profile.Legal, profile.Contact, profile.Sub ?? row.Slug, profile.Custom, profile.CustomStatus, profile.Lang, profile.Langs, profile.Trial);

        var today = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime);
        var days = (await Sql.ListAsync(conn, null, "SELECT day, active_users FROM ten.usage_snapshot WHERE tenant_id = $1 AND day > $2 ORDER BY day",
            r => (r.GetFieldValue<DateOnly>(0), (long)r.GetInt32(1)), ct, id, today.AddDays(-30))).ToDictionary(x => x.Item1, x => x.Item2);
        long last = 0;
        var dau = Enumerable.Range(0, 30).Select(i => today.AddDays(i - 29)).Select(d =>
        {
            if (days.TryGetValue(d, out var v)) last = v;
            return new DayUsers(d.ToString("yyyy-MM-dd"), days.ContainsKey(d) ? v : last);
        }).ToList();
        var kpis = new TenantKpis(row.ActiveUsers, row.Documents, row.StorageBytes, row.AiTokens, dau.Skip(16).Select(d => d.Users).ToList());

        var plan = (await Sql.ListAsync(conn, null, """
            SELECT f.feature_key, f.enabled FROM ten.tenant_profile p JOIN ten.plan_feature f ON f.plan_id = p.plan_id WHERE p.tenant_id = $1
            """, r => (r.GetString(0), r.GetBoolean(1)), ct, id)).ToDictionary(x => x.Item1, x => x.Item2);
        var overrides = (await Sql.ListAsync(conn, null, "SELECT feature_key, enabled, reason FROM ten.tenant_feature_override WHERE tenant_id = $1",
            r => (r.GetString(0), r.GetBoolean(1), r.GetString(2)), ct, id)).ToDictionary(x => x.Item1, x => (x.Item2, x.Item3));
        var features = FeatureResolution.Resolve(plan, overrides).Select(f => new FeatureState(f.Key, f.Enabled, f.PlanEnabled, f.Overridden, f.Reason)).ToList();

        var term = (await Sql.ListAsync(conn, null, """
            SELECT status, requested_at, retention_days, purge_after, legal_hold, export_key IS NOT NULL, certificate_key IS NOT NULL, purged_at
            FROM ten.termination WHERE tenant_id = $1
            """, r => (Status: r.GetString(0), At: r.GetFieldValue<DateTimeOffset>(1), Days: r.GetInt32(2), PurgeAfter: r.D(3), Hold: r.GetBoolean(4),
                Export: r.GetBoolean(5), Cert: r.GetBoolean(6), Purged: r.D(7)), ct, id)).FirstOrDefault();
        TerminationState? termination = term.Status is null ? null : new TerminationState(term.Status, term.At, term.Days, term.PurgeAfter, term.Hold,
            term.Export, term.Cert, term.Purged, TerminationSteps(term.Status, term.Export, term.Cert));

        var migrations = await Sql.ListAsync(conn, null, """
            SELECT id, from_region, to_region, reason, requested_by, approved_by, status, requested_at FROM ten.region_migration_request
            WHERE tenant_id = $1 ORDER BY requested_at DESC
            """, r => new RegionMigrationDto(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.S(5), r.GetString(6),
                r.GetFieldValue<DateTimeOffset>(7)), ct, id);
        return new TenantDetail(tenant, kpis, dau, features, termination, migrations);
    }

    internal static IReadOnlyList<TerminationStep> TerminationSteps(string status, bool exportReady, bool certReady)
    {
        string S(bool done, bool active) => done ? "done" : active ? "active" : "pending";
        return status switch
        {
            "blocked" => [new("export", exportReady ? "done" : "active"), new("retention", "blocked"), new("purge", "pending"), new("certificate", "pending")],
            "failed" => [new("export", exportReady ? "done" : "blocked"), new("retention", "pending"), new("purge", "pending"), new("certificate", "pending")],
            _ =>
            [
                new("export", S(exportReady, status == "exporting")),
                new("retention", S(status is "purging" or "purged", status == "retention")),
                new("purge", S(status == "purged", status == "purging")),
                new("certificate", S(certReady, status == "purged" && !certReady)),
            ],
        };
    }

    public async Task<ProvisioningDto> ProvisioningAsync(Guid id, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        var status = await Sql.ListAsync(conn, null, "SELECT status FROM kernel.tenant WHERE id = $1", r => r.GetString(0), ct, id);
        if (status.Count == 0) throw new NotFoundException();
        var steps = (await Sql.ListAsync(conn, null, "SELECT step, status FROM ten.provisioning_step WHERE tenant_id = $1", r => (r.GetString(0), r.GetString(1)), ct, id))
            .ToDictionary(x => x.Item1, x => x.Item2);
        return new ProvisioningDto(id, status[0], Provisioning.Steps.Select(s => new ProvisioningStepDto(s, steps.GetValueOrDefault(s, "done"))).ToList());
    }
}

/// <summary>Operator-plane tenant commands: create, plan, flags, suspend/reactivate, region migration requests (TEN-01/02/04).</summary>
public sealed class TenantCommands(PlatformDb db, OperatorContext ctx, OperatorAudit audit, TenantScopes scopes, TenantQueries queries,
    IJobScheduler jobs, ITenantDirectoryReader directory, IOptions<TenOptions> options, IClock clock)
{
    public async Task<ProvisioningDto> CreateAsync(CreateTenantRequest r, CancellationToken ct)
    {
        var op = ctx.Required;
        var errors = new Dictionary<string, string[]>();
        Validation.Text(errors, "nameEn", r.NameEn, 2, 120);
        if (r.NameAr is { Length: > 120 }) errors["nameAr"] = ["2-120 characters"];
        Validation.Text(errors, "legalEntity", r.LegalEntity, 2, 200);
        if (!Validation.Email(r.PrimaryContactEmail)) errors["primaryContactEmail"] = ["email"];
        if (!Validation.Email(r.AdminEmail)) errors["adminEmail"] = ["email"];
        if (r.DefaultLanguage is not ("en" or "ar")) errors["defaultLanguage"] = ["en or ar"];
        if (r.Edition is null || !Editions.All.Contains(r.Edition)) errors["edition"] = ["shared, dedicated or onprem"];
        if (r.PlanId is null) errors["planId"] = ["required"];
        if (r.Region is null) errors["region"] = ["required"];
        if (r.AdminName is { Length: > 120 }) errors["adminName"] = ["max 120"];
        Validation.Require(errors);
        if (!options.Value.Regions.Contains(r.Region!) || Regions.Known.All(x => x.Key != r.Region)) throw new EpmsProblemException(422, "region_not_configured");
        var sub = r.Subdomain?.Trim() ?? "";
        var avail = await queries.AvailabilityAsync(sub, ct);
        if (!avail.Available) throw new EpmsProblemException(422, "subdomain_" + avail.Reason);

        var id = Guid.CreateVersion7();
        var name = r.NameEn!.Trim();
        var planCode = await db.InTransactionAsync(async (conn, tx) =>
        {
            var plan = await Sql.ListAsync(conn, tx, "SELECT code FROM ten.plan WHERE id = $1 AND is_active", x => x.GetString(0), ct, r.PlanId!.Value);
            if (plan.Count == 0) throw new EpmsProblemException(422, "plan_not_found");
            try
            {
                await Sql.ExecAsync(conn, tx, """
                    INSERT INTO kernel.tenant (id, slug, name_en, name_ar, region, edition, status, time_zone, default_language)
                    VALUES ($1, $2, $3, $4, $5, $6, 'provisioning', $7, $8)
                    """, ct, id, sub, name, string.IsNullOrWhiteSpace(r.NameAr) ? name : r.NameAr.Trim(), r.Region, r.Edition, TenantTime.ZoneFor(r.Region!), r.DefaultLanguage);
                await Sql.ExecAsync(conn, tx, """
                    INSERT INTO ten.tenant_profile (tenant_id, legal_entity, primary_contact_email, plan_id, subdomain, created_by_operator, languages, renews_at)
                    VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
                    """, ct, id, r.LegalEntity!.Trim(), r.PrimaryContactEmail!.Trim(), r.PlanId!.Value, sub, op.ActorId,
                    new[] { "en", "ar" }, DateOnly.FromDateTime(clock.UtcNow.UtcDateTime).AddYears(1));
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                throw new EpmsProblemException(422, "subdomain_taken");
            }
            foreach (var s in Provisioning.Steps)
                await Sql.ExecAsync(conn, tx, "INSERT INTO ten.provisioning_step (tenant_id, step, status) VALUES ($1, $2, 'pending')", ct, id, s);
            foreach (var s in OnboardingSteps.All)
                await Sql.ExecAsync(conn, tx, "INSERT INTO ten.tenant_onboarding_step (tenant_id, step, status) VALUES ($1, $2, 'pending')", ct, id, s);
            await audit.PlatformAsync(op, "tenant.created", "tenant", id.ToString(), id, null,
                new { slug = sub, name, region = r.Region, edition = r.Edition, plan = plan[0], admin_email = r.AdminEmail!.Trim().ToLowerInvariant(), admin_name = r.AdminName }, ct, conn, tx);
            return plan[0];
        }, ct);
        directory.Invalidate();
        jobs.EnqueueForTenant<ProvisionTenantJob>(id, $"ten.provision:{id}",
            new ProvisionTenantJob.Args(r.AdminEmail!.Trim().ToLowerInvariant(), string.IsNullOrWhiteSpace(r.AdminName) ? null : r.AdminName.Trim(), op.ActorId, planCode));
        return await queries.ProvisioningAsync(id, ct);
    }

    public async Task RetryProvisioningAsync(Guid id, CancellationToken ct)
    {
        var p = await queries.ProvisioningAsync(id, ct);
        if (p.Status != TenantStatuses.Provisioning) throw new EpmsProblemException(409, "conflict");
        await using var conn = await db.OpenAsync(ct);
        var admin = (await Sql.ListAsync(conn, null, """
            SELECT a.after->>'admin_email', a.after->>'admin_name', coalesce(pl.code, '') FROM ten.tenant_profile pr JOIN ten.plan pl ON pl.id = pr.plan_id
            LEFT JOIN LATERAL (SELECT after FROM ten.platform_audit_event WHERE tenant_id = $1 AND action = 'tenant.created' ORDER BY seq DESC LIMIT 1) a ON true
            WHERE pr.tenant_id = $1
            """, r => (r.S(0), r.S(1), r.GetString(2)), ct, id)).FirstOrDefault();
        if (admin.Item1 is null) throw new EpmsProblemException(409, "conflict");
        jobs.EnqueueForTenant<ProvisionTenantJob>(id, $"ten.provision:{id}:{Guid.NewGuid():N}", new ProvisionTenantJob.Args(admin.Item1, admin.Item2, ctx.Required.ActorId, admin.Item3));
    }

    public async Task<TenantDetail> ChangePlanAsync(Guid id, ChangePlanRequest req, CancellationToken ct)
    {
        var op = ctx.Required;
        if (req.PlanId is null) throw new ValidationFailedException(new Dictionary<string, string[]> { ["planId"] = ["required"] });
        var (from, to) = await db.InTransactionAsync(async (conn, tx) =>
        {
            var cur = await Sql.ListAsync(conn, tx, """
                SELECT p.code, p.version FROM ten.tenant_profile pr JOIN ten.plan p ON p.id = pr.plan_id JOIN kernel.tenant t ON t.id = pr.tenant_id
                WHERE pr.tenant_id = $1 AND t.status <> 'purged' FOR UPDATE OF pr
                """, r => $"{r.GetString(0)} v{r.GetInt32(1)}", ct, id);
            if (cur.Count == 0) throw new NotFoundException();
            var next = await Sql.ListAsync(conn, tx, "SELECT code, version FROM ten.plan WHERE id = $1 AND is_active", r => $"{r.GetString(0)} v{r.GetInt32(1)}", ct, req.PlanId.Value);
            if (next.Count == 0) throw new EpmsProblemException(422, "plan_not_found");
            await Sql.ExecAsync(conn, tx, "UPDATE ten.tenant_profile SET plan_id = $2 WHERE tenant_id = $1", ct, id, req.PlanId.Value);
            await audit.PlatformAsync(op, "tenant.plan_changed", "tenant", id.ToString(), id, new { plan = cur[0] }, new { plan = next[0] }, ct, conn, tx);
            return (cur[0], next[0]);
        }, ct);
        await scopes.RunAsync(id, op, async (sp, c) =>
        {
            var changed = await sp.GetRequiredService<FlagWriter>().ApplyAsync(id, c);
            var uow = sp.GetRequiredService<IUnitOfWork>();
            await uow.ExecuteAsync(async cc =>
            {
                sp.GetRequiredService<IAuditWriter>().Record("tenant.plan_changed", "tenant", id.ToString(), new { plan = from }, new { plan = to });
                var outbox = sp.GetRequiredService<IOutbox>();
                outbox.Publish(new PlanChanged(id, from, to));
                foreach (var f in changed) outbox.Publish(new FeatureFlagChanged(id, f.Key, f.Enabled, "plan"));
                await sp.GetRequiredService<QuotaService>().EvaluateAsync(cc);
            }, c);
        }, ct);
        return await queries.DetailAsync(id, ct);
    }

    public async Task<TenantDetail> SetFeatureAsync(Guid id, string key, FeatureOverrideRequest req, CancellationToken ct)
    {
        var op = ctx.Required;
        if (!FeatureKeys.Known(key)) throw new NotFoundException();
        if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Trim().Length < 3 || req.Reason.Length > 500) throw new EpmsProblemException(422, "reason_required");
        var detail = await queries.DetailAsync(id, ct);
        var plan = detail.Features.First(f => f.Key == key).PlanEnabled;
        await db.InTransactionAsync(async (conn, tx) =>
        {
            if (req.Enabled == plan)
                await Sql.ExecAsync(conn, tx, "DELETE FROM ten.tenant_feature_override WHERE tenant_id = $1 AND feature_key = $2", ct, id, key);
            else
                await Sql.ExecAsync(conn, tx, """
                    INSERT INTO ten.tenant_feature_override (tenant_id, feature_key, enabled, reason, set_by, set_at) VALUES ($1, $2, $3, $4, $5, $6)
                    ON CONFLICT (tenant_id, feature_key) DO UPDATE SET enabled = EXCLUDED.enabled, reason = EXCLUDED.reason, set_by = EXCLUDED.set_by, set_at = EXCLUDED.set_at
                    """, ct, id, key, req.Enabled, req.Reason.Trim(), op.ActorId, clock.UtcNow);
            await audit.PlatformAsync(op, "tenant.feature_override", "feature_flag", key, id, new { enabled = detail.Features.First(f => f.Key == key).Enabled },
                new { enabled = req.Enabled, reason = req.Reason.Trim() }, ct, conn, tx);
            return true;
        }, ct);
        await scopes.RunAsync(id, op, async (sp, c) =>
        {
            await sp.GetRequiredService<FlagWriter>().ApplyAsync(id, c);
            await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(_ =>
            {
                sp.GetRequiredService<IAuditWriter>().Record("tenant.feature_override", "feature_flag", key, after: new { enabled = req.Enabled, reason = req.Reason.Trim() });
                sp.GetRequiredService<IOutbox>().Publish(new FeatureFlagChanged(id, key, req.Enabled, "override"));
                return Task.CompletedTask;
            }, c);
        }, ct);
        return await queries.DetailAsync(id, ct);
    }

    public async Task<TenantDetail> SuspendAsync(Guid id, ReasonRequest req, CancellationToken ct) =>
        await LifecycleAsync(id, req, from: [TenantStatuses.Active, TenantStatuses.Trial], to: _ => TenantStatuses.Suspended, "tenant.suspended",
            (outbox, reason) => outbox.Publish(new TenantSuspended(id, reason)), ct);

    public async Task<TenantDetail> ReactivateAsync(Guid id, ReasonRequest req, CancellationToken ct) =>
        await LifecycleAsync(id, req, from: [TenantStatuses.Suspended], to: trialEnds => trialEnds > clock.UtcNow ? TenantStatuses.Trial : TenantStatuses.Active,
            "tenant.reactivated", (outbox, _) => outbox.Publish(new TenantReactivated(id)), ct);

    private async Task<TenantDetail> LifecycleAsync(Guid id, ReasonRequest req, string[] from, Func<DateTimeOffset?, string> to, string action,
        Action<IOutbox, string> publish, CancellationToken ct)
    {
        var op = ctx.Required;
        if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Trim().Length < 3 || req.Reason.Length > 500) throw new EpmsProblemException(422, "reason_required");
        var reason = req.Reason.Trim();
        await db.InTransactionAsync(async (conn, tx) =>
        {
            var cur = await Sql.ListAsync(conn, tx, """
                SELECT t.status, p.trial_ends_at FROM kernel.tenant t LEFT JOIN ten.tenant_profile p ON p.tenant_id = t.id WHERE t.id = $1 FOR UPDATE OF t
                """, r => (r.GetString(0), r.D(1)), ct, id);
            if (cur.Count == 0) throw new NotFoundException();
            if (!from.Contains(cur[0].Item1)) throw new EpmsProblemException(409, "invalid_tenant_status");
            var next = to(cur[0].Item2);
            await Sql.ExecAsync(conn, tx, "UPDATE kernel.tenant SET status = $2 WHERE id = $1", ct, id, next);
            await audit.PlatformAsync(op, action, "tenant", id.ToString(), id, new { status = cur[0].Item1 }, new { status = next, reason }, ct, conn, tx);
            return true;
        }, ct);
        directory.Invalidate();
        await scopes.RunAsync(id, op, async (sp, c) => await sp.GetRequiredService<IUnitOfWork>().ExecuteAsync(_ =>
        {
            sp.GetRequiredService<IAuditWriter>().Record(action, "tenant", id.ToString(), after: new { reason });
            publish(sp.GetRequiredService<IOutbox>(), reason);
            return Task.CompletedTask;
        }, c), ct);
        return await queries.DetailAsync(id, ct);
    }

    public async Task<RegionMigrationDto> RequestRegionMigrationAsync(Guid id, RegionMigrationRequest req, CancellationToken ct)
    {
        var op = ctx.Required;
        if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Trim().Length < 10) throw new EpmsProblemException(422, "reason_required");
        if (req.ToRegion is null || !options.Value.Regions.Contains(req.ToRegion)) throw new EpmsProblemException(422, "region_not_configured");
        return await db.InTransactionAsync(async (conn, tx) =>
        {
            var from = await Sql.ListAsync(conn, tx, "SELECT region FROM kernel.tenant WHERE id = $1 AND status <> 'purged'", r => r.GetString(0), ct, id);
            if (from.Count == 0) throw new NotFoundException();
            if (from[0] == req.ToRegion) throw new EpmsProblemException(422, "region_unchanged");
            var rid = Guid.CreateVersion7();
            await Sql.ExecAsync(conn, tx, """
                INSERT INTO ten.region_migration_request (id, tenant_id, from_region, to_region, reason, requested_by, requested_at, status)
                VALUES ($1, $2, $3, $4, $5, $6, $7, 'requested')
                """, ct, rid, id, from[0], req.ToRegion, req.Reason.Trim(), op.ActorId, clock.UtcNow);
            await audit.PlatformAsync(op, "tenant.region_migration_requested", "region_migration", rid.ToString(), id, new { region = from[0] },
                new { region = req.ToRegion, reason = req.Reason.Trim() }, ct, conn, tx);
            return new RegionMigrationDto(rid, from[0], req.ToRegion, req.Reason.Trim(), op.ActorId, null, "requested", clock.UtcNow);
        }, ct);
    }

    /// <summary>BR-23: a second, different operator approves. The data move itself follows the M23 runbook; region stays until then.</summary>
    public async Task<RegionMigrationDto> ApproveRegionMigrationAsync(Guid requestId, CancellationToken ct)
    {
        var op = ctx.Required;
        return await db.InTransactionAsync(async (conn, tx) =>
        {
            var row = (await Sql.ListAsync(conn, tx, """
                SELECT tenant_id, from_region, to_region, reason, requested_by, status, requested_at FROM ten.region_migration_request WHERE id = $1 FOR UPDATE
                """, r => (Tenant: r.GetGuid(0), From: r.GetString(1), To: r.GetString(2), Reason: r.GetString(3), By: r.GetString(4), Status: r.GetString(5),
                    At: r.GetFieldValue<DateTimeOffset>(6)), ct, requestId)).FirstOrDefault();
            if (row.By is null) throw new NotFoundException();
            if (row.Status != "requested") throw new EpmsProblemException(409, "conflict");
            if (row.By == op.ActorId) throw new EpmsProblemException(422, "second_operator_required");
            await Sql.ExecAsync(conn, tx, "UPDATE ten.region_migration_request SET status = 'approved', approved_by = $2, approved_at = $3 WHERE id = $1",
                ct, requestId, op.ActorId, clock.UtcNow);
            await audit.PlatformAsync(op, "tenant.region_migration_approved", "region_migration", requestId.ToString(), row.Tenant, null,
                new { from = row.From, to = row.To, requested_by = row.By }, ct, conn, tx);
            return new RegionMigrationDto(requestId, row.From, row.To, row.Reason, row.By, op.ActorId, "approved", row.At);
        }, ct);
    }
}
