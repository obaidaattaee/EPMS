using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Epms.Kernel.Events;
using Epms.Kernel.Tenancy;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Ten.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M19 integration: operator plane auth (realm, MFA, platform keys, tenant identities refused), tenant list/stats/detail/CSV, region immutability
/// (trigger + two-operator migration request), the provisioning saga, plans and flags, suspension (403 + paused recurring jobs), quotas (402 on
/// create, reads keep working, one alert per threshold), TEN-09 grants (dual audit, read-only, revoke cut-off), onboarding, domains, and the
/// termination pipeline (export contents, purge leaves nothing, certificate). Each test works on its own tenant where it changes state.
/// </summary>
[Collection("epms")]
public sealed class TenTests(EpmsFixture f)
{
    private const string Op = "/api/v1/operator";

    private HttpClient Operator(string? handle = "faris", bool mfa = true)
    {
        var c = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://operator.localhost"), AllowAutoRedirect = false });
        if (handle is not null) c.DefaultRequestHeaders.Add("X-Dev-Operator", handle);
        if (!mfa) c.DefaultRequestHeaders.Add("X-Dev-Operator-Mfa", "false");
        return c;
    }

    /// <summary>A tenant-side client with explicit bundles (works on tenants without seeded dev users).</summary>
    private HttpClient TenantAs(string slug, string roles) => f.Client(tenant: slug, user: "x-" + roles.Replace(',', '-'), roles: roles);

    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private static async Task<string> Code(HttpResponseMessage r, HttpStatusCode status)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("code").GetString()!;
    }

    private async Task<Guid> PlanId(string code) =>
        (await Ok(await Operator().GetAsync($"{Op}/plans"))).EnumerateArray().First(p => p.GetProperty("code").GetString() == code).GetProperty("id").GetGuid();

    /// <summary>Runs the oldest captured background job only (the worker's next step).</summary>
    private async Task RunNextJobAsync()
    {
        Assert.True(f.Jobs.Pending.TryDequeue(out var job));
        await using var scope = f.Services.CreateAsyncScope();
        await (Task)job.Method.Invoke(scope.ServiceProvider.GetRequiredService(job.Type), job.Args.ToArray())!;
    }

    private Task<long> Super(string sql) => f.ScalarAsync(sql, null, f.SuperConnectionString);

    /// <summary>Creates and provisions a tenant through the wizard API (jobs drained like the worker would).</summary>
    private async Task<(Guid Id, string Slug)> CreateTenantAsync(string prefix, string plan = "enterprise", string edition = "shared")
    {
        var slug = $"{prefix}{Guid.NewGuid():N}"[..20];
        var r = await Operator().PostAsJsonAsync($"{Op}/tenants", new
        {
            nameEn = $"Acme {slug}", legalEntity = "Acme Industries LLC", primaryContactEmail = "it@acme.example", defaultLanguage = "en", region = "ksa",
            edition, planId = await PlanId(plan), subdomain = slug, adminEmail = $"admin@{slug}.example", adminName = "Acme Admin",
        });
        Assert.Equal(HttpStatusCode.Accepted, r.StatusCode);
        var id = (await Ok(r)).GetProperty("tenantId").GetGuid();
        await f.DrainJobsAsync();
        return (id, slug);
    }

    // ── Operator plane authentication and authorization ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Operator_plane_needs_an_operator_with_mfa_and_platform_keys()
    {
        Assert.Equal("operator_unauthenticated", await Code(await Operator(null).GetAsync($"{Op}/tenants"), HttpStatusCode.Unauthorized));
        Assert.Equal("mfa_required", await Code(await Operator(mfa: false).GetAsync($"{Op}/tenants"), HttpStatusCode.Forbidden));
        Assert.Equal("operator_unauthenticated", await Code(await Operator("nobody").GetAsync($"{Op}/tenants"), HttpStatusCode.Unauthorized));
        // A tenant identity (dev user, even with every tenant permission) is not an operator, on any host.
        var tenantAdmin = f.Client(user: "u01", roles: "tenant_admin");
        Assert.Equal("operator_unauthenticated", await Code(await tenantAdmin.GetAsync($"{Op}/tenants"), HttpStatusCode.Unauthorized));
        Assert.Equal("operator_unauthenticated", await Code(await tenantAdmin.PostAsJsonAsync($"{Op}/tenants", new { }), HttpStatusCode.Unauthorized));
        // Sami may view but not manage; nobody but plan managers edits plans.
        Assert.Equal(HttpStatusCode.OK, (await Operator("sami").GetAsync($"{Op}/tenants")).StatusCode);
        Assert.Equal("forbidden", await Code(await Operator("sami").PostAsJsonAsync($"{Op}/tenants", new { }), HttpStatusCode.Forbidden));
        Assert.Equal("forbidden", await Code(await Operator("lama").PostAsJsonAsync($"{Op}/plans", new { }), HttpStatusCode.Forbidden));
        var me = await Ok(await Operator().GetAsync($"{Op}/me"));
        Assert.Contains("platform.plans.manage", me.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));
    }

    [Fact]
    public async Task Tenant_list_stats_detail_and_csv_are_metadata_only()
    {
        var page = await Ok(await Operator().GetAsync($"{Op}/tenants?limit=200"));
        var slugs = page.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("slug").GetString()).ToList();
        foreach (var s in new[] { "nour", "gnb", "mosa", "desertlog", "alwaha", "erg", "nordic", "horizon" }) Assert.Contains(s, slugs);
        var gnb = page.GetProperty("items").EnumerateArray().First(t => t.GetProperty("slug").GetString() == "gnb");
        Assert.Equal(14200, gnb.GetProperty("activeUsers").GetInt64()); // = the latest usage snapshot
        Assert.Equal("suspended", page.GetProperty("items").EnumerateArray().First(t => t.GetProperty("slug").GetString() == "horizon").GetProperty("status").GetString());
        // Only metadata and usage keys: no names of people, documents or content.
        var keys = gnb.EnumerateObject().Select(p => p.Name).ToHashSet();
        Assert.Subset(new HashSet<string> { "id", "slug", "host", "nameEn", "nameAr", "region", "edition", "planId", "planCode", "planNameEn", "planNameAr", "status",
            "activeUsers", "documents", "storageBytes", "aiTokens", "health", "createdAt" }, keys);

        var filtered = await Ok(await Operator().GetAsync($"{Op}/tenants?region=uae"));
        Assert.All(filtered.GetProperty("items").EnumerateArray(), t => Assert.Equal("uae", t.GetProperty("region").GetString()));
        var two = await Ok(await Operator().GetAsync($"{Op}/tenants?limit=2"));
        Assert.Equal(2, two.GetProperty("items").GetArrayLength());
        var next = await Ok(await Operator().GetAsync($"{Op}/tenants?limit=2&cursor={two.GetProperty("nextCursor").GetString()}"));
        Assert.DoesNotContain(next.GetProperty("items")[0].GetProperty("id").GetGuid(), two.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("id").GetGuid()));

        var stats = await Ok(await Operator().GetAsync($"{Op}/stats"));
        Assert.True(stats.GetProperty("tenants").GetInt64() >= 8);
        Assert.Equal(12, stats.GetProperty("platformUsers").GetArrayLength());
        Assert.Contains("ksa", stats.GetProperty("usersByRegion").EnumerateArray().Select(r => r.GetProperty("region").GetString()));

        var csv = await (await Operator().GetAsync($"{Op}/tenants?format=csv")).Content.ReadAsStringAsync();
        Assert.StartsWith("tenant,name,region,edition,plan,month,active_users,documents,storage_bytes,ai_tokens", csv);
        Assert.Contains("gnb,Gulf National Bank,ksa,dedicated,enterprise,", csv);

        var detail = await Ok(await Operator().GetAsync($"{Op}/tenants/{f.Nour.Id}"));
        Assert.Equal(30, detail.GetProperty("dau").GetArrayLength());
        Assert.Contains("ai.assistant", detail.GetProperty("features").EnumerateArray().Select(x => x.GetProperty("key").GetString()));
        // IDOR: a made-up id is a plain 404.
        Assert.Equal("not_found", await Code(await Operator().GetAsync($"{Op}/tenants/{Guid.NewGuid()}"), HttpStatusCode.NotFound));
    }

    // ── BR-23 region ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Region_is_immutable_and_a_migration_needs_two_operators()
    {
        var gnb = (await f.Services.GetRequiredService<ITenantDirectoryReader>().FindBySlugAsync("gnb", default))!;
        var e = await Assert.ThrowsAsync<PostgresException>(() => f.ScalarAsync($"UPDATE kernel.tenant SET region = 'eu' WHERE id = '{gnb.Id}'", null, f.MigratorConnectionString));
        Assert.Contains("region_immutable", e.MessageText);
        // The tenant plane can't write kernel.tenant at all.
        var e2 = await Assert.ThrowsAsync<PostgresException>(() => f.ScalarAsync($"UPDATE kernel.tenant SET name_en = 'x' WHERE id = '{gnb.Id}'", gnb.Id, f.AppConnectionString));
        Assert.Contains("platform_only", e2.MessageText);

        Assert.Equal("reason_required", await Code(await Operator().PostAsJsonAsync($"{Op}/tenants/{gnb.Id}/region-migration", new { toRegion = "eu", reason = "x" }),
            (HttpStatusCode)422));
        var req = await Ok(await Operator().PostAsJsonAsync($"{Op}/tenants/{gnb.Id}/region-migration", new { toRegion = "eu", reason = "Customer moves its EU operations" }));
        var id = req.GetProperty("id").GetGuid();
        Assert.Equal("second_operator_required", await Code(await Operator().PostAsync($"{Op}/region-migrations/{id}/approve", null), (HttpStatusCode)422));
        var ok = await Ok(await Operator("lama").PostAsync($"{Op}/region-migrations/{id}/approve", null));
        Assert.Equal("approved", ok.GetProperty("status").GetString());
        Assert.Equal("ksa", (await f.Services.GetRequiredService<ITenantDirectoryReader>().FindByIdAsync(gnb.Id, default))!.Region); // record only
        Assert.Equal(2, await Super($"SELECT count(*) FROM ten.platform_audit_event WHERE object_id = '{id}'"));
    }

    // ── Provisioning, plans, flags ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Wizard_validates_subdomains_and_provisions_a_tenant()
    {
        Assert.False((await Ok(await Operator().GetAsync($"{Op}/subdomains/nour/availability"))).GetProperty("available").GetBoolean());
        Assert.Equal("reserved", (await Ok(await Operator().GetAsync($"{Op}/subdomains/admin/availability"))).GetProperty("reason").GetString());
        Assert.True((await Ok(await Operator().GetAsync($"{Op}/subdomains/fresh-name-{Guid.NewGuid():N}"[..40] + "/availability"))).ValueKind == JsonValueKind.Object);
        var body = new
        {
            nameEn = "Acme", legalEntity = "Acme LLC", primaryContactEmail = "it@acme.example", defaultLanguage = "en", region = "ksa", edition = "shared",
            planId = await PlanId("enterprise"), subdomain = "nour", adminEmail = "a@acme.example",
        };
        Assert.Equal("subdomain_taken", await Code(await Operator().PostAsJsonAsync($"{Op}/tenants", body), (HttpStatusCode)422));
        Assert.Equal("subdomain_reserved", await Code(await Operator().PostAsJsonAsync($"{Op}/tenants", body with { subdomain = "operator" }), (HttpStatusCode)422));
        Assert.Equal("region_not_configured", await Code(await Operator().PostAsJsonAsync($"{Op}/tenants", body with { subdomain = "acme-x1", region = "mars" }), (HttpStatusCode)422));
        Assert.Equal(HttpStatusCode.BadRequest, (await Operator().PostAsJsonAsync($"{Op}/tenants", body with { subdomain = "acme-x2", adminEmail = "not-an-email" })).StatusCode);

        var invitesBefore = f.IdentityAdmin.Calls.Count;
        var (id, slug) = await CreateTenantAsync("acme", edition: "dedicated");
        var prov = await Ok(await Operator().GetAsync($"{Op}/tenants/{id}/provisioning"));
        Assert.Equal("active", prov.GetProperty("status").GetString());
        Assert.All(prov.GetProperty("steps").EnumerateArray().Where(s => s.GetProperty("key").GetString() != "search"),
            s => Assert.Equal("done", s.GetProperty("status").GetString()));
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM kernel.tenant_key", id, f.AppConnectionString));
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM iam.\"user\" WHERE email = 'admin@{slug}.example' AND status = 'invited'", id, f.AppConnectionString));
        Assert.Equal(0, await f.ScalarAsync("SELECT count(*) FROM iam.\"user\" WHERE handle IS NOT NULL", id, f.AppConnectionString)); // no dev identities
        Assert.True(f.IdentityAdmin.Calls.Count > invitesBefore);
        Assert.Equal(1, await Super($"SELECT count(*) FROM ten.tenant_profile WHERE tenant_id = '{id}' AND dedicated_database LIKE 'epms_t_%'"));
        Assert.Equal(1, await Super($"SELECT count(*) FROM ten.platform_audit_event WHERE tenant_id = '{id}' AND action = 'tenant.created'"));
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM kernel.outbox_message WHERE type = 'Ten.TenantCreated'", id, f.AppConnectionString));
        // Plan flags are written (Enterprise: AI on, BYOK off).
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM kernel.feature_flag WHERE key = 'ai.assistant' AND enabled AND source = 'plan'", id, f.AppConnectionString));
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM kernel.feature_flag WHERE key = 'byok' AND NOT enabled", id, f.AppConnectionString));
        var list = await Ok(await Operator().GetAsync($"{Op}/tenants?q={slug}"));
        Assert.Equal(1, list.GetProperty("total").GetInt64());
    }

    [Fact]
    public async Task Flag_override_hides_a_feature_in_the_tenant_and_is_audited()
    {
        var (id, slug) = await CreateTenantAsync("flag");
        Assert.Equal("reason_required", await Code(await Operator().PutAsJsonAsync($"{Op}/tenants/{id}/features/ai.assistant", new { enabled = false, reason = "" }), (HttpStatusCode)422));
        var detail = await Ok(await Operator().PutAsJsonAsync($"{Op}/tenants/{id}/features/ai.assistant", new { enabled = false, reason = "Customer opted out" }));
        var flag = detail.GetProperty("features").EnumerateArray().First(x => x.GetProperty("key").GetString() == "ai.assistant");
        Assert.False(flag.GetProperty("enabled").GetBoolean());
        Assert.True(flag.GetProperty("overridden").GetBoolean());
        var me = await Ok(await TenantAs(slug, "tenant_admin").GetAsync("/api/v1/me"));
        Assert.False(me.GetProperty("flags").GetProperty("ai.assistant").GetBoolean());
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM kernel.outbox_message WHERE type = 'Ten.FeatureFlagChanged' AND payload::text LIKE '%ai.assistant%'", id, f.AppConnectionString));
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM kernel.audit_event WHERE action = 'tenant.feature_override' AND actor_type = 'operator'", id, f.AppConnectionString));
        Assert.Equal(1, await Super($"SELECT count(*) FROM ten.platform_audit_event WHERE tenant_id = '{id}' AND action = 'tenant.feature_override'"));
        // Back to the plan value: the override disappears.
        detail = await Ok(await Operator().PutAsJsonAsync($"{Op}/tenants/{id}/features/ai.assistant", new { enabled = true, reason = "Back on" }));
        Assert.False(detail.GetProperty("features").EnumerateArray().First(x => x.GetProperty("key").GetString() == "ai.assistant").GetProperty("overridden").GetBoolean());
    }

    [Fact]
    public async Task Editing_a_plan_creates_a_version_and_tenants_keep_theirs()
    {
        var code = $"p{Guid.NewGuid():N}"[..12];
        var plan = await Ok(await Operator().PostAsJsonAsync($"{Op}/plans", new
        {
            code, nameEn = "Pilot", nameAr = "تجريبية", userLimit = 10, storageGb = 1, aiTokensMonth = 0, features = new Dictionary<string, bool> { ["exceptions"] = true },
        }));
        var v1 = plan.GetProperty("id").GetGuid();
        var (id, _) = await CreateTenantAsync("plan");
        await Ok(await Operator().PatchAsJsonAsync($"{Op}/tenants/{id}/plan", new { planId = v1 }));
        var v2 = await Ok(await Operator().PutAsJsonAsync($"{Op}/plans/{v1}", new { nameEn = "Pilot", nameAr = "تجريبية", userLimit = 20, storageGb = 2, features = new Dictionary<string, bool>() }));
        Assert.Equal(2, v2.GetProperty("version").GetInt32());
        Assert.Equal(1, await Super($"SELECT count(*) FROM ten.tenant_profile WHERE tenant_id = '{id}' AND plan_id = '{v1}'"));
        Assert.Equal("plan_superseded", await Code(await Operator().PutAsJsonAsync($"{Op}/plans/{v1}", new { nameEn = "Pilot", nameAr = "تجريبية" }), HttpStatusCode.Conflict));
        Assert.Equal("plan_not_found", await Code(await Operator().PatchAsJsonAsync($"{Op}/tenants/{id}/plan", new { planId = v1 }), (HttpStatusCode)422));
    }

    // ── Suspension ───────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Suspension_blocks_the_tenant_and_pauses_recurring_jobs()
    {
        var (id, slug) = await CreateTenantAsync("susp");
        var tenantClient = TenantAs(slug, "tenant_admin");
        Assert.Equal(HttpStatusCode.OK, (await tenantClient.GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal("reason_required", await Code(await Operator().PostAsJsonAsync($"{Op}/tenants/{id}/suspend", new { reason = "" }), (HttpStatusCode)422));
        await Ok(await Operator().PostAsJsonAsync($"{Op}/tenants/{id}/suspend", new { reason = "Unpaid invoice" }));
        Assert.Equal("tenant_suspended", await Code(await tenantClient.GetAsync("/api/v1/me"), HttpStatusCode.Forbidden));
        Assert.Equal("invalid_tenant_status", await Code(await Operator().PostAsJsonAsync($"{Op}/tenants/{id}/suspend", new { reason = "Again" }), HttpStatusCode.Conflict));

        var runner = f.Services.CreateScope().ServiceProvider.GetRequiredService<TenantJobRunner>();
        var job = typeof(UsageSnapshotJob).AssemblyQualifiedName!;
        await runner.RunRecurringAsync(job, id, "ten.usage-snapshot", "Asia/Riyadh", default);
        Assert.Equal(0, await Super($"SELECT count(*) FROM ten.usage_snapshot WHERE tenant_id = '{id}'"));

        await Ok(await Operator().PostAsJsonAsync($"{Op}/tenants/{id}/reactivate", new { reason = "Paid" }));
        Assert.Equal(HttpStatusCode.OK, (await tenantClient.GetAsync("/api/v1/me")).StatusCode);
        await runner.RunRecurringAsync(job, id, "ten.usage-snapshot", "Asia/Riyadh", default);
        Assert.Equal(1, await Super($"SELECT count(*) FROM ten.usage_snapshot WHERE tenant_id = '{id}'"));
        await runner.RunRecurringAsync(job, id, "ten.usage-snapshot-again", "Asia/Riyadh", default); // same day twice: one row
        Assert.Equal(1, await Super($"SELECT count(*) FROM ten.usage_snapshot WHERE tenant_id = '{id}'"));
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM kernel.outbox_message WHERE type = 'Ten.TenantSuspended'", id, f.AppConnectionString));
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM kernel.outbox_message WHERE type = 'Ten.TenantReactivated'", id, f.AppConnectionString));
    }

    // ── Quotas ───────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task At_100_percent_only_creations_are_refused_and_each_threshold_alerts_once()
    {
        var code = $"q{Guid.NewGuid():N}"[..12];
        var plan = (await Ok(await Operator().PostAsJsonAsync($"{Op}/plans", new { code, nameEn = "Tiny", nameAr = "صغيرة", userLimit = 2, storageGb = 1 }))).GetProperty("id").GetGuid();
        var (id, slug) = await CreateTenantAsync("quota");
        await Ok(await Operator().PatchAsJsonAsync($"{Op}/tenants/{id}/plan", new { planId = plan }));
        var t = (await f.Services.GetRequiredService<ITenantDirectoryReader>().FindByIdAsync(id, default))!;
        await using (var scope = await f.TenantScope(t))
        {
            var sp = scope.ServiceProvider;
            foreach (var n in new[] { "one", "two" })
                await sp.GetRequiredService<Epms.Kernel.Data.IUnitOfWork>().ExecuteAsync(c => sp.GetRequiredService<IUserProvisioning>().UpsertAsync(
                    new ProvisionedUser($"{n}@{slug}.example", n, null, null, null, null, null, null, null, null, "employee", "sso"), c), default);
        }
        // Storage at 100% too (a large stored file).
        await f.ScalarAsync($"""
            INSERT INTO kernel.file_object (id, tenant_id, owner_module, name, content_type, size, storage_key, status)
            VALUES ('{Guid.NewGuid()}', '{id}', 'test', 'big.bin', 'application/octet-stream', 1073741824, 't/{id}/files/big', 'clean')
            """, id, f.AppConnectionString);

        var admin = TenantAs(slug, "tenant_admin");
        var status = await Ok(await admin.GetAsync("/api/v1/tenant/quota-status"));
        Assert.Contains(status.GetProperty("quotas").EnumerateArray(), q => q.GetProperty("kind").GetString() == "users" && q.GetProperty("blocked").GetBoolean());

        // Creations: 402 with the kind.
        var invite = await admin.PostAsJsonAsync("/api/v1/iam/users/invitations", new { email = $"three@{slug}.example", nameEn = "Three" });
        Assert.Equal("quota_exceeded", await Code(invite, HttpStatusCode.PaymentRequired));
        var upload = await admin.PostAsJsonAsync("/api/v1/kernel/files", new { ownerModule = "lib", name = "a.pdf", contentType = "application/pdf", size = 10 });
        Assert.Equal("quota_exceeded", await Code(upload, HttpStatusCode.PaymentRequired));
        // Reads keep working (and an employee's acknowledgment page, M10, still loads).
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/v1/tenant/subscription")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await TenantAs(slug, "employee").GetAsync("/api/v1/me")).StatusCode);
        // A real employee of the tenant (dev handle on the provisioned SSO user) still reads and opens their acknowledgments.
        await f.ScalarAsync($"UPDATE iam.\"user\" SET handle = 'q-{slug}' WHERE email = 'one@{slug}.example'", id, f.SuperConnectionString);
        var employee = f.Client(tenant: slug, user: $"q-{slug}");
        Assert.Equal(HttpStatusCode.OK, (await employee.GetAsync("/api/v1/lib/documents")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await employee.GetAsync("/api/v1/att/mine")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await TenantAs(slug, "employee").GetAsync("/api/v1/tenant/quota-status")).StatusCode);

        // Thresholds: 80 and 100 once each, however often the job runs.
        await using (var scope = await f.TenantScope(t))
        {
            var q = scope.ServiceProvider.GetRequiredService<QuotaService>();
            await q.EvaluateAsync(default);
            await q.EvaluateAsync(default);
        }
        await using (var scope = await f.TenantScope(t)) await scope.ServiceProvider.GetRequiredService<QuotaService>().EvaluateAsync(default);
        Assert.Equal(2, await f.ScalarAsync("SELECT count(*) FROM ten.quota_alert WHERE kind = 'users' AND cleared_at IS NULL", id, f.AppConnectionString));
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM kernel.outbox_message WHERE type = 'Ten.QuotaThresholdReached' AND payload::text LIKE '%\"users\"%' AND payload::text LIKE '%80%'", id, f.AppConnectionString));

        // The subscription numbers are today's snapshot.
        var sub = await Ok(await admin.GetAsync("/api/v1/tenant/subscription"));
        var users = sub.GetProperty("quotas").EnumerateArray().First(q => q.GetProperty("kind").GetString() == "users");
        Assert.Equal(await f.ScalarAsync("SELECT active_users FROM ten.usage_snapshot WHERE day = current_date", id, f.AppConnectionString), users.GetProperty("used").GetInt64());
        Assert.Equal(100, users.GetProperty("pct").GetInt32());
        Assert.Equal("ksa", sub.GetProperty("region").GetString());
        Assert.Equal(12, sub.GetProperty("trend").GetArrayLength());
        // Without config.org the subscription is closed.
        Assert.Equal(HttpStatusCode.Forbidden, (await TenantAs(slug, "employee").GetAsync("/api/v1/tenant/subscription")).StatusCode);
    }

    // ── TEN-09 operator access ───────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Operator_access_is_approved_time_boxed_read_only_audited_and_revocable()
    {
        var (id, slug) = await CreateTenantAsync("ops");
        Assert.Equal(HttpStatusCode.BadRequest, (await Operator("lama").PostAsJsonAsync($"{Op}/access-requests", new { tenantId = id, reason = "short", windowHours = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Operator("lama").PostAsJsonAsync($"{Op}/access-requests", new { tenantId = id, reason = "Support ticket #4471 — slow search", windowHours = 3 })).StatusCode);
        var req = await Ok(await Operator("lama").PostAsJsonAsync($"{Op}/access-requests", new { tenantId = id, reason = "Support ticket #4471 — slow search", ticketRef = "#4471", windowHours = 2 }));
        var rid = req.GetProperty("id").GetGuid();
        Assert.Equal("pending", req.GetProperty("status").GetString());

        // Not approved yet: no way in, and the refusal is in both logs.
        Assert.Equal("operator_access_required", await Code(await Operator("lama").PostAsync($"{Op}/access-requests/{rid}/session", null), HttpStatusCode.Forbidden));
        Assert.True(await f.ScalarAsync("SELECT count(*) FROM kernel.audit_event WHERE action = 'operator.access_refused' AND actor_type = 'operator'", id, f.AppConnectionString) >= 1);
        Assert.True(await Super($"SELECT count(*) FROM ten.platform_audit_event WHERE tenant_id = '{id}' AND action = 'operator.access_refused'") >= 1);

        // Tenant side: hidden from people without operator_access.approve; visible and decidable by the admin.
        Assert.Equal(HttpStatusCode.Forbidden, (await TenantAs(slug, "employee").PostAsync($"/api/v1/tenant/operator-access/{rid}/approve", null)).StatusCode);
        var admin = TenantAs(slug, "tenant_admin");
        var rows = await Ok(await admin.GetAsync("/api/v1/tenant/operator-access"));
        Assert.Equal("pending", rows.EnumerateArray().First(r => r.GetProperty("id").GetGuid() == rid).GetProperty("status").GetString());
        var approved = await Ok(await admin.PostAsync($"/api/v1/tenant/operator-access/{rid}/approve", null));
        Assert.True(approved.GetProperty("active").GetBoolean());
        Assert.Equal(TimeSpan.FromHours(2), approved.GetProperty("endsAt").GetDateTimeOffset() - approved.GetProperty("startsAt").GetDateTimeOffset());
        Assert.Equal("invalid_request_status", await Code(await admin.PostAsync($"/api/v1/tenant/operator-access/{rid}/approve", null), HttpStatusCode.Conflict));
        // Another operator can't use Lama's grant.
        Assert.Equal("operator_access_required", await Code(await Operator("faris").PostAsync($"{Op}/access-requests/{rid}/session", null), HttpStatusCode.Forbidden));

        // Open tenant (read-only): one-time link → cookie on the tenant host.
        var link = (await Ok(await Operator("lama").PostAsync($"{Op}/access-requests/{rid}/session", null))).GetProperty("url").GetString()!;
        var token = Uri.UnescapeDataString(link[(link.IndexOf("token=", StringComparison.Ordinal) + 6)..]);
        var browser = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"http://{slug}.localhost"), AllowAutoRedirect = false });
        var start = await browser.GetAsync($"/bff/operator-session?token={Uri.EscapeDataString(token)}");
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        Assert.Equal("/", start.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync($"/bff/operator-session?token={Uri.EscapeDataString(token)}")).StatusCode); // reused link: refused (login?error)
        var me = await Ok(await browser.GetAsync("/api/v1/me"));
        Assert.Equal("operator:lama", me.GetProperty("userId").GetString());
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/v1/tenant/quota-status")).StatusCode);
        // Writes are refused even with a grant.
        Assert.Equal("operator_read_only", await Code(await browser.PatchAsJsonAsync("/api/v1/me/preferences", new { preferredLanguage = "ar" }), HttpStatusCode.Forbidden));
        // Every read is in the tenant's own log, tagged operator, with the request id.
        Assert.True(await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE action = 'operator.read' AND actor_type = 'operator' AND actor_id = 'operator:lama' AND after::text LIKE '%{rid}%'",
            id, f.SuperConnectionString) >= 2);
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM kernel.audit_event WHERE action = 'operator.write_refused'", id, f.AppConnectionString));
        // The operator's tenant-host cookie doesn't work on another tenant.
        var elsewhere = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://nour.localhost"), AllowAutoRedirect = false });
        var cookie = start.Headers.GetValues("Set-Cookie").First().Split(';')[0];
        elsewhere.DefaultRequestHeaders.Add("Cookie", cookie);
        Assert.Equal("tenant_mismatch", await Code(await elsewhere.GetAsync("/api/v1/me"), HttpStatusCode.Forbidden));

        // Revoke: the very next request is refused.
        await Ok(await admin.PostAsync($"/api/v1/tenant/operator-access/{rid}/revoke", null));
        Assert.Equal("operator_access_required", await Code(await browser.GetAsync("/api/v1/me"), HttpStatusCode.Forbidden));
        var list = await Ok(await Operator("lama").GetAsync($"{Op}/access-requests"));
        Assert.Equal("revoked", list.EnumerateArray().First(r => r.GetProperty("id").GetGuid() == rid).GetProperty("status").GetString());
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM kernel.outbox_message WHERE type = 'Ten.OperatorAccessRevoked'", id, f.AppConnectionString));
    }

    [Fact]
    public async Task An_approved_window_ends_by_itself()
    {
        var (id, slug) = await CreateTenantAsync("exp");
        var rid = (await Ok(await Operator("sami").PostAsJsonAsync($"{Op}/access-requests", new { tenantId = id, reason = "Assist framework import mapping", windowHours = 2 })))
            .GetProperty("id").GetGuid();
        await Ok(await TenantAs(slug, "tenant_admin").PostAsync($"/api/v1/tenant/operator-access/{rid}/approve", null));
        Assert.Equal(HttpStatusCode.OK, (await Operator("sami").PostAsync($"{Op}/access-requests/{rid}/session", null)).StatusCode);
        f.Clock.Offset = TimeSpan.FromHours(2).Add(TimeSpan.FromSeconds(1));
        try
        {
            Assert.Equal("operator_access_required", await Code(await Operator("sami").PostAsync($"{Op}/access-requests/{rid}/session", null), HttpStatusCode.Forbidden));
            var t = (await f.Services.GetRequiredService<ITenantDirectoryReader>().FindByIdAsync(id, default))!;
            await using var scope = await f.TenantScope(t);
            await scope.ServiceProvider.GetRequiredService<AccessExpiryJob>().RunAsync(new TenantJobContext(id, "t", null), default);
        }
        finally { f.Clock.Offset = TimeSpan.Zero; }
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM kernel.audit_event WHERE action = 'operator.access_expired'", id, f.AppConnectionString));
    }

    // ── Onboarding, domains, switcher, health ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Onboarding_checklist_computes_and_records_steps()
    {
        var (_, slug) = await CreateTenantAsync("onb");
        var admin = TenantAs(slug, "tenant_admin");
        var o = await Ok(await admin.GetAsync("/api/v1/tenant/onboarding"));
        Assert.Equal(6, o.GetProperty("total").GetInt32());
        Assert.Equal("pending", o.GetProperty("steps")[0].GetProperty("status").GetString()); // the invited admin hasn't signed in yet
        Assert.Equal("reason_required", await Code(await admin.PutAsJsonAsync("/api/v1/tenant/onboarding/org_data", new { status = "skipped" }), (HttpStatusCode)422));
        o = await Ok(await admin.PutAsJsonAsync("/api/v1/tenant/onboarding/org_data", new { status = "skipped", reason = "Org chart comes from HR later" }));
        Assert.Equal("skipped", o.GetProperty("steps").EnumerateArray().First(s => s.GetProperty("key").GetString() == "org_data").GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync("/api/v1/tenant/onboarding/nope", new { status = "done" })).StatusCode);
        // Nour: an IdP is linked, so Single sign-on is done without a manual tick.
        var nour = await Ok(await f.Client(user: "u09").GetAsync("/api/v1/tenant/onboarding"));
        var sso = nour.GetProperty("steps").EnumerateArray().First(s => s.GetProperty("key").GetString() == "sso");
        Assert.Equal("done", sso.GetProperty("status").GetString());
        Assert.True(sso.GetProperty("auto").GetBoolean());
    }

    private sealed class FakeDns : Epms.Modules.Ten.Infrastructure.IDnsResolver
    {
        public System.Collections.Concurrent.ConcurrentDictionary<string, string[]> Txt { get; } = new();
        public System.Collections.Concurrent.ConcurrentDictionary<string, IPAddress[]> Hosts { get; } = new();
        public Task<IReadOnlyList<string>> TxtAsync(string name, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(Txt.GetValueOrDefault(name) ?? []);
        public Task<IReadOnlyList<IPAddress>> AddressesAsync(string host, CancellationToken ct) => Task.FromResult<IReadOnlyList<IPAddress>>(Hosts.GetValueOrDefault(host) ?? []);
    }

    private sealed class FakeCertificates : Epms.Modules.Ten.Infrastructure.ICertificateIssuer
    {
        public System.Collections.Concurrent.ConcurrentDictionary<string, string> Status { get; } = new();
        public Task RequestAsync(Guid tenantId, string domain, CancellationToken ct) { Status.TryAdd(domain, "pending"); return Task.CompletedTask; }
        public Task<string> StatusAsync(Guid tenantId, string domain, CancellationToken ct) => Task.FromResult(Status.GetValueOrDefault(domain) ?? "pending");
    }

    [Fact]
    public async Task Custom_domain_needs_txt_proof_pointing_and_an_issued_certificate_and_is_unique()
    {
        var dns = new FakeDns();
        var certs = new FakeCertificates();
        using var app = f.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.AddSingleton<Epms.Modules.Ten.Infrastructure.IDnsResolver>(dns);
            s.AddSingleton<Epms.Modules.Ten.Infrastructure.ICertificateIssuer>(certs);
        }));
        HttpClient As(string slug)
        {
            var c = app.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"http://{slug}.localhost"), AllowAutoRedirect = false });
            c.DefaultRequestHeaders.Add("X-Dev-User", "x-dom-admin");
            c.DefaultRequestHeaders.Add("X-Dev-Roles", "tenant_admin");
            return c;
        }
        var (id, slug) = await CreateTenantAsync("dom");
        var admin = As(slug);
        var d = await Ok(await admin.GetAsync("/api/v1/tenant/domains"));
        Assert.Equal(slug, d.GetProperty("subdomain").GetString());
        Assert.Equal("domain_reserved", await Code(await admin.PutAsJsonAsync("/api/v1/tenant/custom-domain", new { domain = "x.localhost" }), (HttpStatusCode)422));
        Assert.Equal("domain_invalid", await Code(await admin.PutAsJsonAsync("/api/v1/tenant/custom-domain", new { domain = "not a domain" }), (HttpStatusCode)422));

        var domain = $"policies.{slug}.example";
        d = await Ok(await admin.PutAsJsonAsync("/api/v1/tenant/custom-domain", new { domain = domain.ToUpperInvariant() + "." }));
        Assert.Equal(domain, d.GetProperty("customDomain").GetString()); // canonical form
        Assert.Equal("pending_dns", d.GetProperty("customDomainStatus").GetString());
        var txt = d.GetProperty("records").EnumerateArray().First(r => r.GetProperty("type").GetString() == "TXT");
        Assert.Equal($"_epms-challenge.{domain}", txt.GetProperty("name").GetString());
        var token = txt.GetProperty("value").GetString()!;

        // Pointing at the ingress alone proves nothing.
        dns.Hosts["ingress.epms.localhost"] = [IPAddress.Parse("10.0.0.10")];
        dns.Hosts[domain] = [IPAddress.Parse("10.0.0.10")];
        d = await Ok(await admin.PostAsync("/api/v1/tenant/custom-domain/verify", null));
        Assert.Equal(("failed", "txt_missing"), (d.GetProperty("customDomainStatus").GetString(), d.GetProperty("failureReason").GetString()));
        dns.Txt[$"_epms-challenge.{domain}"] = ["epms-verify=someone-elses-token"];
        d = await Ok(await admin.PostAsync("/api/v1/tenant/custom-domain/verify", null));
        Assert.Equal("txt_mismatch", d.GetProperty("failureReason").GetString());
        // The right token but not pointing at the ingress: still not verified (both conditions).
        dns.Txt[$"_epms-challenge.{domain}"] = [token];
        dns.Hosts[domain] = [IPAddress.Parse("192.0.2.1")];
        d = await Ok(await admin.PostAsync("/api/v1/tenant/custom-domain/verify", null));
        Assert.Equal("not_pointing_to_ingress", d.GetProperty("failureReason").GetString());

        dns.Hosts[domain] = [IPAddress.Parse("10.0.0.10")];
        d = await Ok(await admin.PostAsync("/api/v1/tenant/custom-domain/verify", null));
        Assert.Equal("issuing", d.GetProperty("customDomainStatus").GetString());
        d = await Ok(await admin.PostAsync("/api/v1/tenant/custom-domain/verify", null)); // certificate still pending
        Assert.Equal("issuing", d.GetProperty("customDomainStatus").GetString());
        Assert.Equal(0, await Super($"SELECT count(*) FROM kernel.tenant WHERE custom_domain = '{domain}'")); // not resolvable yet
        certs.Status[domain] = "issued";
        d = await Ok(await admin.PostAsync("/api/v1/tenant/custom-domain/verify", null));
        Assert.Equal("active", d.GetProperty("customDomainStatus").GetString());
        Assert.Equal(1, await Super($"SELECT count(*) FROM kernel.tenant WHERE id = '{id}' AND custom_domain = '{domain}'"));
        // The tenant now resolves on its own domain too; the token/tenant check still applies there.
        var onDomain = app.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"http://{domain}"), AllowAutoRedirect = false });
        onDomain.DefaultRequestHeaders.Add("X-Dev-User", "x-dom-admin");
        onDomain.DefaultRequestHeaders.Add("X-Dev-Roles", "tenant_admin");
        Assert.Equal(slug, (await Ok(await onDomain.GetAsync("/api/v1/me"))).GetProperty("tenant").GetProperty("slug").GetString());
        onDomain.DefaultRequestHeaders.Add("X-Dev-Org", "nour");
        Assert.Equal("tenant_mismatch", await Code(await onDomain.GetAsync("/api/v1/me"), HttpStatusCode.Forbidden));

        // Another tenant can't claim it (any spelling), even with DNS pointing at the shared ingress and its own TXT.
        var (_, other) = await CreateTenantAsync("dom2");
        Assert.Equal("domain_taken", await Code(await As(other).PutAsJsonAsync("/api/v1/tenant/custom-domain", new { domain = domain.ToUpperInvariant() }), HttpStatusCode.Conflict));
        d = await Ok(await admin.DeleteAsync("/api/v1/tenant/custom-domain"));
        Assert.Equal(JsonValueKind.Null, d.GetProperty("customDomain").ValueKind);
        Assert.Equal(0, await Super($"SELECT count(*) FROM kernel.tenant WHERE custom_domain = '{domain}'"));
        Assert.Equal(HttpStatusCode.Forbidden, (await TenantAs(slug, "employee").GetAsync("/api/v1/tenant/domains")).StatusCode);
    }

    [Fact]
    public async Task Switcher_lists_the_current_tenant_and_refuses_others()
    {
        var mine = await Ok(await f.Client(user: "u06").GetAsync("/api/v1/me/tenants"));
        Assert.Contains(mine.EnumerateArray(), t => t.GetProperty("slug").GetString() == "nour" && t.GetProperty("current").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Client(user: "u06").PostAsJsonAsync("/api/v1/me/switch-tenant", new { slug = "gnb" })).StatusCode);
    }

    [Fact]
    public async Task Health_page_has_six_services_with_90_days()
    {
        var h = await Ok(await Operator("sami").GetAsync($"{Op}/health"));
        Assert.Equal(6, h.GetProperty("services").GetArrayLength());
        Assert.All(h.GetProperty("services").EnumerateArray(), s => Assert.Equal(90, s.GetProperty("days").GetArrayLength()));
        Assert.Equal(24, h.GetProperty("latency").GetArrayLength());
        Assert.True(h.GetProperty("incidents").GetArrayLength() >= 3);
        Assert.Equal("forbidden", await Code(await Operator("sami").PostAsJsonAsync($"{Op}/health/incidents", new { service = "ai" }), HttpStatusCode.Forbidden));
        var inc = await Ok(await Operator().PostAsJsonAsync($"{Op}/health/incidents", new { service = "ai", severity = "degraded", titleEn = "AI p95 above SLO", durationMinutes = 15 }));
        Assert.Equal("ai", inc.GetProperty("service").GetString());
        h = await Ok(await Operator().GetAsync($"{Op}/health"));
        Assert.Equal("degraded", h.GetProperty("status").GetString());
        Assert.Equal("degraded", h.GetProperty("services").EnumerateArray().First(s => s.GetProperty("key").GetString() == "ai").GetProperty("status").GetString());
        await f.ScalarAsync("UPDATE ten.service_day SET status = 'up' WHERE day = current_date", null, f.SuperConnectionString);
    }

    // ── TEN-08 termination ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Termination_exports_purges_everything_and_issues_a_certificate()
    {
        var (id, slug) = await CreateTenantAsync("term");
        var name = $"Acme {slug}";
        var t = (await f.Services.GetRequiredService<ITenantDirectoryReader>().FindByIdAsync(id, default))!;
        // Some data: users, a stored file, an audit trail.
        await using (var scope = await f.TenantScope(t))
            await scope.ServiceProvider.GetRequiredService<Epms.Kernel.Data.IUnitOfWork>().ExecuteAsync(c => scope.ServiceProvider.GetRequiredService<IUserProvisioning>().UpsertAsync(
                new ProvisionedUser($"emp@{slug}.example", "Employee", null, null, null, null, null, null, null, null, "employee", "sso"), c), default);
        f.Store.Objects[$"t/{id}/files/sample"] = [1, 2, 3];
        await f.ScalarAsync($"""
            INSERT INTO kernel.file_object (id, tenant_id, owner_module, name, content_type, size, storage_key, status)
            VALUES ('{Guid.NewGuid()}', '{id}', 'test', 'sample.bin', 'application/octet-stream', 3, 't/{id}/files/sample', 'pending')
            """, id, f.AppConnectionString);

        Assert.Equal("confirm_name_mismatch", await Code(await Operator().PostAsJsonAsync($"{Op}/tenants/{id}/terminate", new { confirmName = name.ToLowerInvariant() }), (HttpStatusCode)422));
        Assert.Equal("confirm_name_mismatch", await Code(await Operator().PostAsJsonAsync($"{Op}/tenants/{id}/terminate", new { confirmName = name + " " }), (HttpStatusCode)422));
        await f.DrainJobsAsync();
        var started = await Operator().PostAsJsonAsync($"{Op}/tenants/{id}/terminate", new { confirmName = name });
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        Assert.Equal("tenant_suspended", await Code(await TenantAs(slug, "tenant_admin").GetAsync("/api/v1/me"), HttpStatusCode.Forbidden));
        // The DB itself refuses a purge before the export, and from the tenant plane.
        await using (var app = new NpgsqlConnection(f.AppConnectionString))
        {
            await app.OpenAsync();
            await using var cmd = new NpgsqlCommand($"SELECT ten.purge_tenant('{id}')", app);
            Assert.Contains("purge_not_allowed", (await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteScalarAsync())).MessageText);
            await using var plat = new NpgsqlCommand($"SELECT set_config('app.plane', 'platform', false); SELECT ten.purge_tenant('{id}')", app);
            Assert.Contains("export, retention window or legal hold", (await Assert.ThrowsAsync<PostgresException>(() => plat.ExecuteScalarAsync())).MessageText);
        }
        await RunNextJobAsync(); // the export; it queues the purge (retention: Epms:Ten:RetentionDays, 0 in Development)

        var detail = await Ok(await Operator().GetAsync($"{Op}/tenants/{id}"));
        Assert.Equal("retention", detail.GetProperty("termination").GetProperty("status").GetString());
        Assert.True(detail.GetProperty("termination").GetProperty("exportReady").GetBoolean());
        var zip = await Operator().GetAsync($"{Op}/tenants/{id}/termination/export");
        Assert.Equal("application/zip", zip.Content.Headers.ContentType!.MediaType);
        using (var archive = new ZipArchive(await zip.Content.ReadAsStreamAsync()))
        {
            var entries = archive.Entries.Select(e => e.FullName).ToList();
            Assert.Contains("manifest.json", entries);
            Assert.Contains("data/iam.user.jsonl", entries);
            Assert.Contains("data/kernel.audit_event.jsonl", entries);
            Assert.Contains("data/ten.tenant_profile.jsonl", entries);
            using var manifest = JsonDocument.Parse(archive.GetEntry("manifest.json")!.Open());
            Assert.Equal(id, manifest.RootElement.GetProperty("tenant_id").GetGuid());
            // Only this tenant's rows.
            using var users = new StreamReader(archive.GetEntry("data/iam.user.jsonl")!.Open());
            Assert.All((await users.ReadToEndAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries),
                l => Assert.Equal(id, JsonDocument.Parse(l).RootElement.GetProperty("tenant_id").GetGuid()));
        }

        // Retention window still open, then a legal hold: both block the purge (API and DB).
        await Super($"UPDATE ten.termination SET purge_after = now() + interval '1 day' WHERE tenant_id = '{id}'");
        Assert.Equal("retention_window_open", await Code(await Operator().PostAsync($"{Op}/tenants/{id}/termination/purge", null), HttpStatusCode.Conflict));
        await Super($"UPDATE ten.termination SET purge_after = now() - interval '1 minute', legal_hold = true WHERE tenant_id = '{id}'");
        await using (var plat = new NpgsqlConnection(f.AppConnectionString))
        {
            await plat.OpenAsync();
            await using var cmd = new NpgsqlCommand($"SELECT set_config('app.plane', 'platform', false); SELECT ten.purge_tenant('{id}')", plat);
            Assert.Contains("legal hold", (await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteScalarAsync())).MessageText);
        }
        Assert.Equal("legal_hold", await Code(await Operator().PostAsync($"{Op}/tenants/{id}/termination/purge", null), HttpStatusCode.Conflict));
        await Super($"UPDATE ten.termination SET legal_hold = false WHERE tenant_id = '{id}'");

        await Ok(await Operator().PostAsync($"{Op}/tenants/{id}/termination/purge", null));
        await f.DrainJobsAsync();

        detail = await Ok(await Operator().GetAsync($"{Op}/tenants/{id}"));
        Assert.Equal("purged", detail.GetProperty("termination").GetProperty("status").GetString());
        Assert.True(detail.GetProperty("termination").GetProperty("certificateReady").GetBoolean());
        var cert = await Operator().GetAsync($"{Op}/tenants/{id}/termination/certificate");
        Assert.Equal("application/pdf", cert.Content.Headers.ContentType!.MediaType);

        // Nothing of the tenant is left in any tenant table, bucket prefix or key ring.
        await using (var conn = new NpgsqlConnection(f.SuperConnectionString))
        {
            await conn.OpenAsync();
            var tables = new List<string>();
            await using (var q = new NpgsqlCommand("""
                SELECT format('%I.%I', n.nspname, c.relname) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'tenant_id' AND NOT a.attisdropped
                WHERE c.relkind IN ('r', 'p') AND NOT c.relispartition AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'hangfire%'
                  AND n.nspname || '.' || c.relname NOT IN ('ten.tenant_profile', 'ten.termination', 'ten.platform_audit_event', 'ten.region_migration_request', 'ten.provisioning_step')
                """, conn))
            await using (var r = await q.ExecuteReaderAsync())
                while (await r.ReadAsync()) tables.Add(r.GetString(0));
            Assert.True(tables.Count > 100);
            var left = new List<string>();
            foreach (var table in tables)
            {
                await using var c = new NpgsqlCommand($"SELECT count(*) FROM {table} WHERE tenant_id = '{id}'", conn);
                if ((long)(await c.ExecuteScalarAsync())! > 0) left.Add(table);
            }
            Assert.Empty(left);
            // RLS and triggers are back on afterwards.
            await using var forced = new NpgsqlCommand("SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname = 'kernel' AND c.relname = 'audit_event' AND c.relforcerowsecurity", conn);
            Assert.Equal(1L, await forced.ExecuteScalarAsync());
        }
        Assert.DoesNotContain(f.Store.Objects.Keys, k => k.StartsWith($"t/{id}/", StringComparison.Ordinal));
        Assert.Equal("purged", (await f.Services.GetRequiredService<ITenantDirectoryReader>().FindByIdAsync(id, default))!.Status);
        Assert.Equal(HttpStatusCode.NotFound, (await TenantAs(slug, "tenant_admin").GetAsync("/api/v1/me")).StatusCode);
        Assert.Equal(1, await Super($"SELECT count(*) FROM ten.platform_audit_event WHERE tenant_id = '{id}' AND action = 'tenant.purged'"));
        // The immutable audit table still refuses ordinary deletes.
        await Assert.ThrowsAsync<PostgresException>(() => f.ScalarAsync("DELETE FROM kernel.audit_event WHERE seq = 1", f.Nour.Id, f.MigratorConnectionString));
    }

    [Fact]
    public async Task Platform_audit_chain_verifies()
    {
        await Ok(await Operator().PostAsJsonAsync($"{Op}/health/incidents", new { service = "web", severity = "maintenance", titleEn = "Patch window", durationMinutes = 5 }));
        await using var scope = f.Services.CreateAsyncScope();
        await using var conn = await scope.ServiceProvider.GetRequiredService<Epms.Modules.Ten.Infrastructure.PlatformDb>().OpenAsync(default);
        Assert.Null(await scope.ServiceProvider.GetRequiredService<Epms.Modules.Ten.Infrastructure.PlatformAudit>().VerifyAsync(conn, default));
        Assert.True(await Super("SELECT count(*) FROM ten.platform_audit_event") > 0);
        var e = await Assert.ThrowsAsync<PostgresException>(() => Super("UPDATE ten.platform_audit_event SET action = 'x' WHERE seq = 1"));
        Assert.Contains("immutable_record", e.MessageText);
    }

    [Fact]
    public async Task Tenant_plane_cannot_see_platform_tables()
    {
        Assert.Equal(0, await f.ScalarAsync("SELECT count(*) FROM ten.operator", f.Nour.Id, f.AppConnectionString));
        Assert.Equal(0, await f.ScalarAsync("SELECT count(*) FROM ten.platform_audit_event", f.Nour.Id, f.AppConnectionString));
        Assert.Equal(0, await f.ScalarAsync($"SELECT count(*) FROM ten.tenant_profile WHERE tenant_id <> '{f.Nour.Id}'", f.Nour.Id, f.AppConnectionString));
        Assert.Equal(1, await f.ScalarAsync("SELECT count(*) FROM ten.tenant_profile", f.Nour.Id, f.AppConnectionString));
        Assert.True(await f.ScalarAsync("SELECT count(*) FROM ten.plan", f.Nour.Id, f.AppConnectionString) >= 3);
    }
}
