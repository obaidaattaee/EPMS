using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Kernel.Tests.Integration;

/// <summary>M01 identity and access through the real host (dev identities resolve to seeded users).</summary>
[Collection("epms")]
public sealed class IamTests(EpmsFixture f)
{
    private static async Task<string> Code(HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

    private async Task<JsonElement> UserByHandle(HttpClient admin, string q)
    {
        var page = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/iam/users?q={Uri.EscapeDataString(q)}");
        return page.GetProperty("items")[0];
    }

    [Fact]
    public async Task Me_returns_the_seeded_user_with_effective_permissions()
    {
        var me = await f.Client(user: "u01").GetFromJsonAsync<JsonElement>("/api/v1/me");
        Assert.Equal("Sara Al-Qahtani", me.GetProperty("displayName").GetString());
        Assert.Equal("سارة القحطاني", me.GetProperty("displayNameAr").GetString());
        Assert.Equal("FIN", me.GetProperty("user").GetProperty("unit").GetProperty("code").GetString());
        Assert.True(me.GetProperty("permissions").TryGetProperty("self.service", out _));
        Assert.False(me.GetProperty("permissions").TryGetProperty("config.org", out _));
        Assert.Equal("nour", me.GetProperty("tenant").GetProperty("slug").GetString());
    }

    [Fact]
    public async Task Unknown_handle_is_401_unknown_user()
    {
        var res = await f.Client(user: "nobody").GetAsync("/api/v1/me");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Equal("unknown_user", await Code(res));
    }

    [Fact]
    public async Task Users_list_needs_config_org_and_returns_the_organization()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Client(user: "u01").GetAsync("/api/v1/iam/users")).StatusCode);
        var page = await f.Client(user: "u09").GetFromJsonAsync<JsonElement>("/api/v1/iam/users?limit=10");
        Assert.True(page.GetProperty("total").GetInt64() >= 121);
        Assert.Equal(10, page.GetProperty("items").GetArrayLength());
        var stats = await f.Client(user: "u09").GetFromJsonAsync<JsonElement>("/api/v1/iam/users/stats");
        Assert.True(stats.GetProperty("active").GetInt32() > 0);
        Assert.InRange(stats.GetProperty("mfaCoveragePct").GetInt32(), 1, 100);
    }

    [Fact]
    public async Task Effective_permissions_show_the_source_role_and_are_private()
    {
        var admin = f.Client(user: "u09");
        var sara = await UserByHandle(admin, "sara.alqahtani");
        var id = sara.GetProperty("id").GetString();
        var own = await f.Client(user: "u01").GetFromJsonAsync<JsonElement>($"/api/v1/iam/users/{id}/effective-permissions");
        var self = own.EnumerateArray().Single(p => p.GetProperty("key").GetString() == "self.service");
        Assert.NotEmpty(self.GetProperty("sources").EnumerateArray());
        var khalid = await UserByHandle(admin, "khalid.alotaibi");
        Assert.Equal(HttpStatusCode.Forbidden,
            (await f.Client(user: "u01").GetAsync($"/api/v1/iam/users/{khalid.GetProperty("id").GetString()}/effective-permissions")).StatusCode);
    }

    [Fact]
    public async Task Role_changes_take_effect_on_the_next_request()
    {
        var admin = f.Client("test-b", "u09");
        var roles = await admin.GetFromJsonAsync<JsonElement>("/api/v1/iam/roles");
        var baseline = roles.EnumerateArray().First(r => r.GetProperty("userCount").GetInt32() > 0);
        var created = await admin.PostAsJsonAsync("/api/v1/iam/roles", new
        {
            nameEn = "Report readers", nameAr = "قراء التقارير", cloneFrom = baseline.GetProperty("id").GetString(),
            permissions = new Dictionary<string, string> { ["self.service"] = "all", ["audit.verify"] = "all" },
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var role = await created.Content.ReadFromJsonAsync<JsonElement>();

        var u01 = await UserByHandle(admin, "u01@test-b");
        var ids = u01.GetProperty("roles").EnumerateArray().Select(r => r.GetProperty("id").GetString()).Append(role.GetProperty("id").GetString()).ToArray();
        var before = await f.Client("test-b", "u01").GetFromJsonAsync<JsonElement>("/api/v1/me");
        Assert.False(before.GetProperty("permissions").TryGetProperty("audit.verify", out _));
        (await admin.PatchAsJsonAsync($"/api/v1/iam/users/{u01.GetProperty("id").GetString()}", new { roles = ids })).EnsureSuccessStatusCode();
        var after = await f.Client("test-b", "u01").GetFromJsonAsync<JsonElement>("/api/v1/me");
        Assert.Equal("all", after.GetProperty("permissions").GetProperty("audit.verify")[0].GetString());

        // Still assigned → 409 role_in_use.
        var del = await admin.DeleteAsync($"/api/v1/iam/roles/{role.GetProperty("id").GetString()}");
        Assert.Equal(HttpStatusCode.Conflict, del.StatusCode);
        Assert.Equal("role_in_use", await Code(del));
    }

    [Fact]
    public async Task The_last_administrator_cannot_be_suspended()
    {
        var admin = f.Client("test-b", "u09");
        var me = await UserByHandle(admin, "u09@test-b");
        var res = await admin.PostAsync($"/api/v1/iam/users/{me.GetProperty("id").GetString()}/suspend", null);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("last_admin", await Code(res));
    }

    [Fact]
    public async Task Unknown_permission_and_disallowed_scope_are_rejected()
    {
        var admin = f.Client("test-b", "u09");
        var bad = await admin.PostAsJsonAsync("/api/v1/iam/roles", new { nameEn = "X", nameAr = "س", permissions = new Dictionary<string, string> { ["nope.nope"] = "all" } });
        Assert.Equal("unknown_permission", await Code(bad));
        var scope = await admin.PostAsJsonAsync("/api/v1/iam/roles", new { nameEn = "Y", nameAr = "ص", permissions = new Dictionary<string, string> { ["users.manage"] = "own" } });
        Assert.Equal("scope_not_allowed", await Code(scope));
    }

    [Fact]
    public async Task Sod_policy_off_needs_reason_and_confirmation()
    {
        var admin = f.Client("test-b", "u09");
        var res = await admin.PutAsJsonAsync("/api/v1/iam/sod-policy", new { blockSelfApproval = false });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("reason_required", await Code(res));
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Client("test-b", "u01").GetAsync("/api/v1/iam/sod-policy")).StatusCode);
        var sod = await admin.GetFromJsonAsync<JsonElement>("/api/v1/iam/sod-policy");
        Assert.True(sod.GetProperty("blockSelfApproval").GetBoolean());
    }

    [Fact]
    public async Task Security_policy_needs_if_match_and_reports_bad_cidr_lines()
    {
        var admin = f.Client("test-b", "u09");
        var get = await admin.GetAsync("/api/v1/iam/security-policy");
        var etag = get.Headers.ETag!.Tag;
        var body = new
        {
            pwMinLength = 12, lockoutAttempts = 5, mfaRequiredLocal = true, mfaRequiredExternal = true, blockReusedPasswords = true,
            notifyNewDevice = true, sessionTimeoutMin = 30, maxConcurrentSessions = 3, ipAllowlist = "10.0.0.0/8\n999.1.1.1/8",
        };
        Assert.Equal((HttpStatusCode)428, (await admin.PutAsJsonAsync("/api/v1/iam/security-policy", body)).StatusCode);
        var req = new HttpRequestMessage(HttpMethod.Put, "/api/v1/iam/security-policy") { Content = JsonContent.Create(body) };
        req.Headers.TryAddWithoutValidation("If-Match", etag);
        var bad = await admin.SendAsync(req);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var problem = await bad.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid_cidr", problem.GetProperty("code").GetString());
        Assert.Equal("line 2", problem.GetProperty("errors").GetProperty("ipAllowlist")[0].GetString());
    }

    [Fact]
    public async Task Security_policy_out_of_range_values_come_back_per_field()
    {
        // FS-M01-3: a 400 must say which field is wrong, so the page can show it under that field.
        var admin = f.Client("test-b", "u09");
        var get = await admin.GetAsync("/api/v1/iam/security-policy");
        var body = new
        {
            pwMinLength = 3, lockoutAttempts = 50, mfaRequiredLocal = true, mfaRequiredExternal = true, blockReusedPasswords = true,
            notifyNewDevice = true, sessionTimeoutMin = 45, maxConcurrentSessions = 3, ipAllowlist = "",
        };
        var req = new HttpRequestMessage(HttpMethod.Put, "/api/v1/iam/security-policy") { Content = JsonContent.Create(body) };
        req.Headers.TryAddWithoutValidation("If-Match", get.Headers.ETag!.Tag);
        var bad = await admin.SendAsync(req);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var problem = await bad.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("validation_failed", problem.GetProperty("code").GetString());
        var errors = problem.GetProperty("errors");
        Assert.Equal("range:8:64", errors.GetProperty("pwMinLength")[0].GetString());
        Assert.Equal("range:3:20", errors.GetProperty("lockoutAttempts")[0].GetString());
        Assert.Equal("choice:15,30,60,120", errors.GetProperty("sessionTimeoutMin")[0].GetString());
        Assert.False(errors.TryGetProperty("maxConcurrentSessions", out _));
    }

    [Fact]
    public async Task External_users_cannot_enumerate_people()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await f.Client(user: "u10").GetAsync("/api/v1/iam/users/lookup?q=a")).StatusCode);
        var found = await f.Client(user: "u01").GetFromJsonAsync<JsonElement>("/api/v1/iam/users/lookup?q=khalid");
        Assert.Contains(found.EnumerateArray(), u => u.GetProperty("nameEn").GetString() == "Khalid Al-Otaibi");
        Assert.DoesNotContain("employeeNo", found.GetRawText());
        // The shared email domain doesn't make everyone match ("nou" is in every @nour.example address); names that start with it rank first.
        var nou = await f.Client(user: "u01").GetFromJsonAsync<JsonElement>("/api/v1/iam/users/lookup?q=Nou");
        Assert.Equal("Noura Al-Harbi", nou[0].GetProperty("nameEn").GetString());
        Assert.All(nou.EnumerateArray(), u => Assert.Contains("nou", (u.GetProperty("nameEn").GetString() + u.GetProperty("email").GetString()).ToLowerInvariant()));
        Assert.True(nou.GetArrayLength() < 5);
    }

    [Fact]
    public async Task Preferences_persist()
    {
        var c = f.Client("test-b", "u03");
        (await c.PatchAsJsonAsync("/api/v1/me/preferences", new { preferredLanguage = "ar", calendarPref = "hijri" })).EnsureSuccessStatusCode();
        var me = await c.GetFromJsonAsync<JsonElement>("/api/v1/me");
        Assert.Equal("ar", me.GetProperty("preferences").GetProperty("preferredLanguage").GetString());
        Assert.Equal("hijri", me.GetProperty("preferences").GetProperty("calendarPref").GetString());
        var bad = await c.PatchAsJsonAsync("/api/v1/me/preferences", new { themePref = "neon" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task Users_importer_is_registered_with_bilingual_template()
    {
        var res = await f.Client(user: "u09").GetAsync("/api/v1/kernel/importers/iam.users/template");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
    }

    private async Task<string> StartUserImportAsync(HttpClient c, string csv)
    {
        var fileId = await FilePipelineTests.UploadAsync(f, c, "users.csv", System.Text.Encoding.UTF8.GetBytes(csv), "text/csv");
        var job = await (await c.PostAsJsonAsync("/api/v1/kernel/imports", new { importerKey = "iam.users", fileId }))
            .EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(job.GetProperty("columns").EnumerateArray(), x => x.GetString() == "email");
        return job.GetProperty("id").GetString()!;
    }

    [Fact]
    public async Task User_import_commits_in_the_background_with_roles_checked_against_the_importer()
    {
        var admin = f.Client(user: "u09");
        var id = await StartUserImportAsync(admin,
            "email,name_en,org_unit_code,roles\nimp.bg1@nour.example,Imported One,FIN,approver\nimp.bg2@nour.example,Imported Two,HR,\nbad,Bad,FIN,\n");
        var dry = await (await admin.PostAsync($"/api/v1/kernel/imports/{id}/dry-run", null)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, dry.GetProperty("counts").GetProperty("create").GetInt32());
        Assert.Equal(1, dry.GetProperty("counts").GetProperty("error").GetInt32());

        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"/api/v1/kernel/imports/{id}/commit", null)).StatusCode);
        await f.DrainJobsAsync(); // runs as the worker would: no user in the scope
        var done = await admin.GetFromJsonAsync<JsonElement>($"/api/v1/kernel/imports/{id}");
        Assert.Equal("done", done.GetProperty("status").GetString());
        var u = await UserByHandle(admin, "imp.bg1@nour.example");
        Assert.Contains(u.GetProperty("roles").EnumerateArray(), r => r.GetProperty("key").GetString() == "approver");

        // Someone who may import users but can't grant a role they don't cover is stopped at the dry run.
        var limited = f.Client(user: "u01");
        limited.DefaultRequestHeaders.Add("X-Dev-Permissions", "users.import");
        var id2 = await StartUserImportAsync(limited, "email,name_en,org_unit_code,roles\nimp.bg3@nour.example,Imported Three,FIN,tenant_admin\n");
        var refused = await limited.PostAsync($"/api/v1/kernel/imports/{id2}/dry-run", null);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("role_not_grantable", await Code(refused));
    }

    [Fact]
    public async Task User_import_assignment_rules_grant_roles_by_department_and_can_skip_existing_users()
    {
        var admin = f.Client(user: "u09");
        var id = await StartUserImportAsync(admin,
            "email,name_en,org_unit_code\nimp.rule1@nour.example,Rule One,FIN\nimp.rule2@nour.example,Rule Two,HR\nsara.alqahtani@nour.example,Changed Name,FIN\n");
        var set = await admin.PutAsJsonAsync($"/api/v1/kernel/imports/{id}/options", new
        {
            defaultRoles = new[] { "employee" },
            rules = new[] { new { field = "department", value = "fin", roles = new[] { "manager" } } },
            existing = "skip",
        });
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        Assert.Equal("skip", (await set.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("options").GetProperty("existing").GetString());

        var dry = await (await admin.PostAsync($"/api/v1/kernel/imports/{id}/dry-run", null)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, dry.GetProperty("counts").GetProperty("create").GetInt32());
        Assert.Equal(1, dry.GetProperty("counts").GetProperty("unchanged").GetInt32());
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"/api/v1/kernel/imports/{id}/commit", null)).StatusCode);
        await f.DrainJobsAsync();

        static string[] Keys(JsonElement u) => u.GetProperty("roles").EnumerateArray().Select(r => r.GetProperty("key").GetString()!).ToArray();
        Assert.Contains("manager", Keys(await UserByHandle(admin, "imp.rule1@nour.example")));
        var two = Keys(await UserByHandle(admin, "imp.rule2@nour.example"));
        Assert.Contains("employee", two);
        Assert.DoesNotContain("manager", two);
        Assert.Equal("Sara Al-Qahtani", (await UserByHandle(admin, "sara.alqahtani@nour.example")).GetProperty("nameEn").GetString());
        // Rows that carried only the department code don't add a second, unnamed "FIN" department.
        var fin = (await admin.GetFromJsonAsync<JsonElement>("/api/v1/iam/org-units")).EnumerateArray().Where(u => u.GetProperty("code").GetString() == "FIN").ToList();
        Assert.Equal("Finance", Assert.Single(fin).GetProperty("en").GetString());

        // Unknown roles in the rules are refused before anything is written.
        var id2 = await StartUserImportAsync(admin, "email,name_en,org_unit_code\nimp.rule3@nour.example,Rule Three,FIN\n");
        await admin.PutAsJsonAsync($"/api/v1/kernel/imports/{id2}/options", new { defaultRoles = new[] { "no_such_role" } });
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync($"/api/v1/kernel/imports/{id2}/dry-run", null)).StatusCode);
    }

    [Fact]
    public async Task Seeding_upgrades_older_template_roles_additively_and_audits_it()
    {
        // FS-M17-1: simulate a tenant seeded before template version 2 (no rpt.build / rpt.schedule) whose admin removed rpt.view at v1.
        var t = f.TestB.Id;
        await f.ScalarAsync("""
            WITH r AS (SELECT id FROM iam.role WHERE template_key = 'compliance')
            DELETE FROM iam.role_permission WHERE role_id IN (SELECT id FROM r) AND permission_key IN ('rpt.build', 'rpt.schedule', 'rpt.view');
            UPDATE iam.role SET template_version = 1 WHERE template_key = 'compliance';
            SELECT 1
            """, t, f.AppConnectionString);
        try
        {
            await using (var scope = await f.TenantScope(f.TestB))
                await scope.ServiceProvider.GetRequiredService<IReadOnlyList<Epms.Kernel.Modules.IModule>>()
                    .Single(m => m.GetType().Name == "IamModule").SeedAsync(scope.ServiceProvider, f.TestB, default);

            static string Has(string key) =>
                $"SELECT count(*) FROM iam.role_permission p JOIN iam.role r ON r.id = p.role_id WHERE r.template_key = 'compliance' AND p.permission_key = '{key}'";
            Assert.Equal(1, await f.ScalarAsync(Has("rpt.build"), t, f.AppConnectionString));
            Assert.Equal(1, await f.ScalarAsync(Has("rpt.schedule"), t, f.AppConnectionString));
            Assert.Equal(0, await f.ScalarAsync(Has("rpt.view"), t, f.AppConnectionString));
            // Upgraded to the current template version (2 added rpt.build/rpt.schedule; later versions add more).
            Assert.Equal(f.Services.GetRequiredService<Epms.Modules.Iam.Infrastructure.TemplateData>().Version,
                await f.ScalarAsync("SELECT template_version FROM iam.role WHERE template_key = 'compliance'", t, f.AppConnectionString));
            Assert.True(await f.ScalarAsync("SELECT count(*) FROM kernel.audit_event WHERE action = 'iam.role.template_upgraded'", t, f.AppConnectionString) >= 1);

            // Idempotent: a second run changes nothing.
            var events = await f.ScalarAsync("SELECT count(*) FROM kernel.audit_event WHERE action = 'iam.role.template_upgraded'", t, f.AppConnectionString);
            await using (var scope = await f.TenantScope(f.TestB))
                await scope.ServiceProvider.GetRequiredService<IReadOnlyList<Epms.Kernel.Modules.IModule>>()
                    .Single(m => m.GetType().Name == "IamModule").SeedAsync(scope.ServiceProvider, f.TestB, default);
            Assert.Equal(events, await f.ScalarAsync("SELECT count(*) FROM kernel.audit_event WHERE action = 'iam.role.template_upgraded'", t, f.AppConnectionString));
        }
        finally
        {
            await f.ScalarAsync("""
                INSERT INTO iam.role_permission (tenant_id, role_id, permission_key, scope)
                SELECT tenant_id, id, 'rpt.view', 'all' FROM iam.role WHERE template_key = 'compliance' ON CONFLICT DO NOTHING;
                SELECT 1
                """, t, f.AppConnectionString);
        }
    }

    [Fact]
    public async Task An_admin_save_stamps_the_template_version_so_upgrades_never_re_add_a_removed_key()
    {
        // Security review (c): the admin removes rpt.build from Policy Admin while the role is still at v1; the next seed must not re-add it.
        var t = f.TestB.Id;
        var admin = f.Client("test-b", "u09");
        var role = (await admin.GetFromJsonAsync<JsonElement>("/api/v1/iam/roles")).EnumerateArray()
            .Single(r => r.GetProperty("templateKey").GetString() == "policy_admin");
        var id = role.GetProperty("id").GetString();
        var grants = role.GetProperty("permissions").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        await f.ScalarAsync($"UPDATE iam.role SET template_version = 1 WHERE id = '{id}'; SELECT 1", t, f.AppConnectionString);
        try
        {
            var without = grants.Where(g => g.Key != "rpt.build").ToDictionary();
            var put = await admin.PutAsJsonAsync($"/api/v1/iam/roles/{id}", new
            {
                nameEn = role.GetProperty("nameEn").GetString(), nameAr = role.GetProperty("nameAr").GetString(),
                descriptionEn = role.GetProperty("descriptionEn").GetString(), descriptionAr = role.GetProperty("descriptionAr").GetString(), permissions = without,
            });
            Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync());
            Assert.Equal(f.Services.GetRequiredService<Epms.Modules.Iam.Infrastructure.TemplateData>().Version,
                await f.ScalarAsync($"SELECT template_version FROM iam.role WHERE id = '{id}'", t, f.AppConnectionString));
            await using (var scope = await f.TenantScope(f.TestB))
                await scope.ServiceProvider.GetRequiredService<IReadOnlyList<Epms.Kernel.Modules.IModule>>()
                    .Single(m => m.GetType().Name == "IamModule").SeedAsync(scope.ServiceProvider, f.TestB, default);
            Assert.Equal(0, await f.ScalarAsync($"SELECT count(*) FROM iam.role_permission WHERE role_id = '{id}' AND permission_key = 'rpt.build'", t, f.AppConnectionString));
        }
        finally
        {
            Assert.True((await admin.PostAsync($"/api/v1/iam/roles/{id}/reset-to-template", null)).IsSuccessStatusCode);
        }
    }
}
