using Epms.Kernel.Data;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Ten.Contracts;
using Epms.Modules.Ten.Domain;
using Epms.Modules.Ten.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Epms.Modules.Ten.Application;

/// <summary>
/// M19 §11 seed (idempotent). Platform (once): the Business/Enterprise/Government plans, operators Faris/Lama/Sami, 90 days of service health
/// and three incidents. With "nour": the other seven mockup tenants (metadata, 12 months of usage, statuses), the access requests of
/// operator/access.html. Every tenant: a profile on a plan (existing flags kept as overrides), onboarding rows and today's usage.
/// </summary>
internal static class TenSeeder
{
    private sealed record PlanSeed(string Code, string NameEn, string NameAr, string DescEn, string DescAr, int? Users, int? StorageGb, long? Ai, int? Frameworks, string[] Features);

    private static readonly PlanSeed[] Plans =
    [
        new("business", "Business", "الأعمال", "Core policy lifecycle for mid-market", "دورة السياسات الأساسية للشركات المتوسطة", 1000, 50, 2_000_000, 3,
            [FeatureKeys.DocsPublic]),
        new("enterprise", "Enterprise", "المؤسسات", "Full platform with AI and frameworks", "المنصة كاملة مع الذكاء والأطر", 25000, 200, 10_000_000, 20,
            [FeatureKeys.Exceptions, FeatureKeys.Violations, FeatureKeys.AiAssistant, FeatureKeys.AiAuthoring, FeatureKeys.PortalExternal, FeatureKeys.DocsPublic, FeatureKeys.ApiPublic]),
        new("government", "Government", "الحكومي", "Sovereign & air-gapped deployments", "نشر سيادي ومعزول", null, null, null, null, [.. FeatureKeys.All]),
    ];

    private sealed record MockTenant(string Slug, string NameEn, string NameAr, string Region, string Edition, string Plan, int Users, int Docs, int StorageGb,
        double AiMillions, string Status, string Since, string[] ExtraFeatures);

    private static readonly MockTenant[] Mock =
    [
        new("gnb", "Gulf National Bank", "بنك الخليج الوطني", "ksa", "dedicated", "enterprise", 14200, 1890, 412, 7.4, "active", "2025-08-01", [FeatureKeys.SiemStreaming, FeatureKeys.Byok, FeatureKeys.HostingDedicated]),
        new("mosa", "Ministry of Sample Affairs", "وزارة الشؤون (نموذج)", "ksa", "onprem", "government", 23900, 4120, 860, 0, "active", "2025-11-15", []),
        new("desertlog", "Desert Logistics", "لوجستيات الصحراء", "ksa", "shared", "business", 860, 118, 12, 0.4, "active", "2026-03-02", []),
        new("alwaha", "Al Waha Hospitals", "مستشفيات الواحة", "ksa", "dedicated", "enterprise", 6100, 2210, 233, 3.1, "active", "2025-10-20", [FeatureKeys.HostingDedicated]),
        new("erg", "Emirates Retail Group", "مجموعة الإمارات للتجزئة", "uae", "shared", "business", 3400, 260, 31, 1.2, "active", "2026-05-11", []),
        new("nordic", "Nordic Energy AB", "نورديك للطاقة", "eu", "shared", "enterprise", 1900, 412, 27, 0.9, "trial", "2026-11-20", []),
        new("horizon", "Horizon Telecom", "هورايزن للاتصالات", "ksa", "shared", "business", 1150, 96, 9, 0, "suspended", "2025-12-01", []),
    ];

    private static readonly (string Handle, string Name, string Email, string[] Perms)[] Operators =
    [
        ("faris", "Ops · Faris", "faris@ops.epms.example", [.. PlatformPermissions.All]),
        ("lama", "Ops · Lama", "lama@ops.epms.example", [PlatformPermissions.TenantsView, PlatformPermissions.TenantsManage, PlatformPermissions.AccessRequest, PlatformPermissions.HealthView]),
        ("sami", "Ops · Sami", "sami@ops.epms.example", [PlatformPermissions.TenantsView, PlatformPermissions.AccessRequest, PlatformPermissions.HealthView]),
    ];

    public static async Task SeedAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        var db = sp.GetRequiredService<PlatformDb>();
        var now = sp.GetRequiredService<IClock>().UtcNow;
        await using (var conn = await db.OpenAsync(ct))
        {
            await PlatformAsync(conn, now, ct);
            if (tenant.Slug == "nour") await MockTenantsAsync(conn, now, ct);
            await ProfileAsync(conn, tenant, now, ct);
        }
        // Flags that already exist and differ from the plan stay as they are, recorded as overrides (nothing changes for a seeded tenant).
        await KeepFlagsAsync(sp, tenant, ct);
        await using (var conn = await db.OpenAsync(ct))
        {
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            var hasToday = await Sql.ScalarLongAsync(conn, null, "SELECT count(*) FROM ten.usage_snapshot WHERE tenant_id = $1 AND day = $2", ct, tenant.Id, today);
            if (hasToday > 0) return;
        }
        if (TenantStatuses.Usable(tenant.Status)) await sp.GetRequiredService<QuotaService>().SnapshotAsync(ct);
    }

    private static async Task PlatformAsync(NpgsqlConnection conn, DateTimeOffset now, CancellationToken ct)
    {
        foreach (var p in Plans)
        {
            if (await Sql.ScalarLongAsync(conn, null, "SELECT count(*) FROM ten.plan WHERE code = $1", ct, p.Code) > 0) continue;
            var id = Guid.CreateVersion7();
            await Sql.ExecAsync(conn, null, """
                INSERT INTO ten.plan (id, code, version, name_en, name_ar, description_en, description_ar, user_limit, storage_gb, ai_tokens_month, max_frameworks, created_by)
                VALUES ($1, $2, 1, $3, $4, $5, $6, $7, $8, $9, $10, 'system:seed')
                """, ct, id, p.Code, p.NameEn, p.NameAr, p.DescEn, p.DescAr,
                p.Users is null ? Sql.Null(NpgsqlTypes.NpgsqlDbType.Integer) : p.Users.Value, p.StorageGb is null ? Sql.Null(NpgsqlTypes.NpgsqlDbType.Integer) : p.StorageGb.Value,
                p.Ai is null ? Sql.Null(NpgsqlTypes.NpgsqlDbType.Bigint) : p.Ai.Value, p.Frameworks is null ? Sql.Null(NpgsqlTypes.NpgsqlDbType.Integer) : p.Frameworks.Value);
            foreach (var k in FeatureKeys.All)
                await Sql.ExecAsync(conn, null, "INSERT INTO ten.plan_feature (plan_id, feature_key, enabled) VALUES ($1, $2, $3)", ct, id, k, p.Features.Contains(k));
        }
        foreach (var (handle, name, email, perms) in Operators)
            await Sql.ExecAsync(conn, null, """
                INSERT INTO ten.operator (id, handle, email, name, permissions) VALUES ($1, $2, $3, $4, $5) ON CONFLICT (handle) DO NOTHING
                """, ct, Guid.CreateVersion7(), handle, email, name, perms);

        if (await Sql.ScalarLongAsync(conn, null, "SELECT count(*) FROM ten.service_day", ct) == 0)
        {
            string[] services = ["web", "api", "search", "ai", "notifications", "filescan"];
            int[] p95 = [182, 240, 610, 2400, 95, 820];
            double[] up = [99.99, 99.98, 99.95, 99.91, 99.99, 99.97];
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            for (var i = 0; i < services.Length; i++)
                for (var k = 0; k < 90; k++)
                {
                    // The mockup's bar pattern (operator/health.html): a few red and amber days; today is green.
                    var status = k == 89 ? "up" : (k * 7 + i * 13) % 53 == 0 ? "down" : (k * 11 + i * 5) % 29 == 0 ? "degraded" : "up";
                    await Sql.ExecAsync(conn, null, "INSERT INTO ten.service_day (service, day, status, p95_ms, uptime_pct) VALUES ($1, $2, $3, $4, $5) ON CONFLICT DO NOTHING",
                        ct, services[i], today.AddDays(k - 89), status, p95[i], (decimal)(status == "down" ? up[i] - 0.5 : status == "degraded" ? up[i] - 0.05 : Math.Min(100, up[i] + 0.01)));
                }
            var y = now.Year;
            (string Svc, string Sev, string En, string Ar, DateTimeOffset At, int Min)[] incidents =
            [
                ("ai", "degraded", "AI assistant latency elevated (resolved)", "ارتفاع زمن المساعد الذكي (تم الحل)", new DateTimeOffset(y, 11, 28, 9, 10, 0, TimeSpan.Zero), 34),
                ("search", "maintenance", "Scheduled maintenance — search re-index", "صيانة مجدولة — إعادة فهرسة البحث", new DateTimeOffset(y, 11, 16, 2, 0, 0, TimeSpan.Zero), 60),
                ("notifications", "degraded", "Notification queue delay (resolved)", "تأخر طابور الإشعارات (تم الحل)", new DateTimeOffset(y, 11, 2, 13, 5, 0, TimeSpan.Zero), 12),
            ];
            foreach (var x in incidents)
                await Sql.ExecAsync(conn, null, """
                    INSERT INTO ten.incident (id, service, severity, title_en, title_ar, started_at, duration_minutes, created_by) VALUES ($1, $2, $3, $4, $5, $6, $7, 'system:seed')
                    """, ct, Guid.CreateVersion7(), x.Svc, x.Sev, x.En, x.Ar, x.At, x.Min);
        }
    }

    private static async Task MockTenantsAsync(NpgsqlConnection conn, DateTimeOffset now, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        foreach (var m in Mock)
        {
            if (await Sql.ScalarLongAsync(conn, null, "SELECT count(*) FROM kernel.tenant WHERE slug = $1", ct, m.Slug) > 0) continue;
            var id = Guid.CreateVersion7();
            var since = DateTimeOffset.Parse(m.Since + "T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
            await Sql.ExecAsync(conn, null, """
                INSERT INTO kernel.tenant (id, slug, name_en, name_ar, region, edition, status, time_zone, default_language, created_at)
                VALUES ($1, $2, $3, $4, $5, $6, $7, $8, 'en', $9)
                """, ct, id, m.Slug, m.NameEn, m.NameAr, m.Region, m.Edition, m.Status, TenantTime.ZoneFor(m.Region), since);
            var planId = await PlanIdAsync(conn, m.Plan, ct);
            await Sql.ExecAsync(conn, null, """
                INSERT INTO ten.tenant_profile (tenant_id, legal_entity, primary_contact_email, plan_id, subdomain, created_by_operator, trial_ends_at, renews_at, created_at)
                VALUES ($1, $2, $3, $4, $5, 'operator:faris', $6, $7, $8)
                """, ct, id, m.NameEn, $"it@{m.Slug}.example", planId, m.Slug,
                m.Status == "trial" ? now.AddDays(30) : Sql.Null(NpgsqlTypes.NpgsqlDbType.TimestampTz), DateOnly.FromDateTime(since.UtcDateTime).AddYears(DateTime.UtcNow.Year - since.Year + 1), since);
            foreach (var f in m.ExtraFeatures)
                await Sql.ExecAsync(conn, null, """
                    INSERT INTO ten.tenant_feature_override (tenant_id, feature_key, enabled, reason, set_by) VALUES ($1, $2, true, 'Enterprise+ contract', 'operator:faris')
                    ON CONFLICT DO NOTHING
                    """, ct, id, f);
            foreach (var s in OnboardingSteps.All)
                await Sql.ExecAsync(conn, null, "INSERT INTO ten.tenant_onboarding_step (tenant_id, step, status, completed_at) VALUES ($1, $2, 'done', $3) ON CONFLICT DO NOTHING",
                    ct, id, s, since.AddDays(14));
            // 12 months of growth, then the last 30 days daily (DAU chart), ending at the mockup's figures.
            for (var i = 0; i < 12; i++)
            {
                var day = new DateOnly(today.Year, today.Month, 1).AddMonths(i - 11).AddDays(14);
                if (day >= today.AddDays(-30) || day < DateOnly.FromDateTime(since.UtcDateTime)) continue;
                var f = 0.6 + 0.4 * i / 11.0;
                await UsageAsync(conn, id, day, (int)(m.Users * f), (int)(m.Docs * f), (long)(m.StorageGb * f * 1_073_741_824L), (long)(m.AiMillions * f * 1_000_000), ct);
            }
            for (var d = 29; d >= 0; d--)
            {
                var wave = d == 0 ? 1 : 0.93 + 0.07 * Math.Sin(d / 3.0) - (today.AddDays(-d).DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday ? 0.25 : 0);
                await UsageAsync(conn, id, today.AddDays(-d), m.Status == "suspended" ? 0 : (int)(m.Users * wave), m.Docs, m.StorageGb * 1_073_741_824L, (long)(m.AiMillions * 1_000_000), ct);
            }
        }

        // operator/access.html: one pending (Nour), approved ones and a rejected one.
        if (await Sql.ScalarLongAsync(conn, null, "SELECT count(*) FROM ten.operator_access_request", ct) > 0) return;
        var ops = (await Sql.ListAsync(conn, null, "SELECT handle, id, name FROM ten.operator", r => (r.GetString(0), r.GetGuid(1), r.GetString(2)), ct))
            .ToDictionary(x => x.Item1, x => (x.Item2, x.Item3));
        var tenants = (await Sql.ListAsync(conn, null, "SELECT slug, id FROM kernel.tenant", r => (r.GetString(0), r.GetGuid(1)), ct)).ToDictionary(x => x.Item1, x => x.Item2);
        (string Tenant, string Op, string Reason, string? Ticket, int Hours, string Status, double AgoHours)[] reqs =
        [
            ("nour", "faris", "Investigate slow search (ticket #4471)", "#4471", 4, "pending", 1),
            ("gnb", "lama", "Data migration verification after the October release", null, 8, "approved", 2),
            ("nour", "faris", "Assist framework import mapping for NCA ECC", null, 2, "approved", 72),
            ("alwaha", "sami", "Investigate slow search (ticket #4398)", "#4398", 2, "denied", 120),
        ];
        foreach (var r in reqs)
        {
            if (!tenants.TryGetValue(r.Tenant, out var tid)) continue;
            var (oid, oname) = ops[r.Op];
            var at = now.AddHours(-r.AgoHours);
            var approved = r.Status == "approved";
            await Sql.ExecAsync(conn, null, """
                INSERT INTO ten.operator_access_request (id, tenant_id, operator_id, operator_handle, operator_name, reason, ticket_ref, window_hours, status, requested_at,
                    decided_by, decided_at, starts_at, ends_at)
                VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14)
                """, ct, Guid.CreateVersion7(), tid, oid, r.Op, oname, r.Reason, r.Ticket, r.Hours, r.Status == "approved" && r.AgoHours > r.Hours ? "expired" : r.Status, at,
                r.Status == "pending" ? null : "seed", r.Status == "pending" ? Sql.Null(NpgsqlTypes.NpgsqlDbType.TimestampTz) : at.AddMinutes(10),
                approved ? at.AddMinutes(10) : Sql.Null(NpgsqlTypes.NpgsqlDbType.TimestampTz), approved ? at.AddMinutes(10).AddHours(r.Hours) : Sql.Null(NpgsqlTypes.NpgsqlDbType.TimestampTz));
        }
    }

    private static Task UsageAsync(NpgsqlConnection conn, Guid id, DateOnly day, int users, int docs, long bytes, long ai, CancellationToken ct) =>
        Sql.ExecAsync(conn, null, """
            INSERT INTO ten.usage_snapshot (tenant_id, day, active_users, documents, storage_bytes, ai_tokens) VALUES ($1, $2, $3, $4, $5, $6) ON CONFLICT DO NOTHING
            """, ct, id, day, users, docs, bytes, ai);

    private static async Task<Guid> PlanIdAsync(NpgsqlConnection conn, string code, CancellationToken ct) =>
        (await Sql.ListAsync(conn, null, "SELECT id FROM ten.plan WHERE code = $1 AND is_active", r => r.GetGuid(0), ct, code)).First();

    private static async Task ProfileAsync(NpgsqlConnection conn, TenantInfo tenant, DateTimeOffset now, CancellationToken ct)
    {
        if (await Sql.ScalarLongAsync(conn, null, "SELECT count(*) FROM ten.tenant_profile WHERE tenant_id = $1", ct, tenant.Id) > 0) return;
        var planId = await PlanIdAsync(conn, "enterprise", ct);
        await Sql.ExecAsync(conn, null, """
            INSERT INTO ten.tenant_profile (tenant_id, legal_entity, primary_contact_email, plan_id, subdomain, created_by_operator, renews_at)
            VALUES ($1, $2, $3, $4, $5, 'system:seed', $6) ON CONFLICT DO NOTHING
            """, ct, tenant.Id, tenant.NameEn, $"admin@{tenant.Slug}.example", planId, tenant.Slug, DateOnly.FromDateTime(now.UtcDateTime).AddMonths(7));
        // Nour (M19 §11): admin, languages and branding were set up at go-live; the rest is computed from the modules.
        string[] done = tenant.Slug == "nour" ? ["admin", "languages", "branding"] : [];
        foreach (var s in OnboardingSteps.All)
            await Sql.ExecAsync(conn, null, """
                INSERT INTO ten.tenant_onboarding_step (tenant_id, step, status, completed_by, completed_at) VALUES ($1, $2, $3, $4, $5) ON CONFLICT DO NOTHING
                """, ct, tenant.Id, s, done.Contains(s) ? "done" : "pending", done.Contains(s) ? "system:seed" : null,
                done.Contains(s) ? now.AddDays(-60) : Sql.Null(NpgsqlTypes.NpgsqlDbType.TimestampTz));
    }

    private static async Task KeepFlagsAsync(IServiceProvider sp, TenantInfo tenant, CancellationToken ct)
    {
        var session = sp.GetRequiredService<DbSession>();
        var uow = sp.GetRequiredService<IUnitOfWork>();
        var flags = sp.GetRequiredService<FlagWriter>();
        await uow.ExecuteAsync(async c =>
        {
            var conn = await session.OpenAsync(c);
            var existing = (await Sql.ListAsync(conn, session.Transaction, "SELECT key, enabled FROM kernel.feature_flag", r => (r.GetString(0), r.GetBoolean(1)), c))
                .ToDictionary(x => x.Item1, x => x.Item2);
            // A tenant that already had flags (seeded before plans existed): unknown keys were off, so keep every value as it was.
            if (existing.Count == 0) return;
            foreach (var f in await flags.ResolveAsync(tenant.Id, c))
                if (existing.GetValueOrDefault(f.Key) is var on && on != f.Enabled)
                    await Sql.ExecAsync(conn, session.Transaction, """
                        INSERT INTO ten.tenant_feature_override (tenant_id, feature_key, enabled, reason, set_by) VALUES ($1, $2, $3, $4, 'system:seed')
                        ON CONFLICT (tenant_id, feature_key) DO NOTHING
                        """, c, tenant.Id, f.Key, on, on ? "Enabled before plans were introduced" : "Not available yet in this deployment");
        }, ct);
        await flags.ApplyAsync(tenant.Id, ct);
    }
}
