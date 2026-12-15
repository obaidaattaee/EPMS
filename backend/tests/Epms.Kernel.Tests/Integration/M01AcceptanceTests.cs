using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M01 acceptance: the permission sweep (10 templates + a custom role) over every identity and access endpoint,
/// one audit event per sensitive action, no personal data in logs, and template roles equal to the checked-in matrix.
/// </summary>
[Collection("epms")]
public sealed class M01AcceptanceTests(EpmsFixture f)
{
    private static readonly string[] Templates =
        ["tenant_admin", "policy_admin", "compliance", "author", "approver", "manager", "employee", "auditor", "investigator", "external"];

    private const string Admin = "config.org", UsersManage = "users.manage", RolesManage = "roles.manage",
        Security = "security.manage", Sod = "sod.policy.manage";

    private sealed record Probe(string Name, HttpMethod Method, string Path, object? Body, string[] AnyOf, string? IfMatch = null);

    /// <summary>Every M01 endpoint with harmless input: unknown ids, invalid bodies, a stale If-Match.</summary>
    private static readonly Probe[] Probes =
    [
        new("list users", HttpMethod.Get, "/api/v1/iam/users", null, [Admin, UsersManage]),
        new("user stats", HttpMethod.Get, "/api/v1/iam/users/stats", null, [Admin, UsersManage]),
        new("get user", HttpMethod.Get, $"/api/v1/iam/users/{Guid.Empty}", null, [Admin, UsersManage]),
        new("effective permissions", HttpMethod.Get, $"/api/v1/iam/users/{Guid.Empty}/effective-permissions", null, [Admin, UsersManage]),
        new("invite", HttpMethod.Post, "/api/v1/iam/users/invitations", new { nameEn = "", email = "not-an-email" }, [Admin, UsersManage]),
        new("update user", HttpMethod.Patch, $"/api/v1/iam/users/{Guid.Empty}", new { nameEn = "x" }, [Admin, UsersManage]),
        new("suspend", HttpMethod.Post, $"/api/v1/iam/users/{Guid.Empty}/suspend", null, [Admin, UsersManage]),
        new("reactivate", HttpMethod.Post, $"/api/v1/iam/users/{Guid.Empty}/reactivate", null, [Admin, UsersManage]),
        new("reset mfa", HttpMethod.Post, $"/api/v1/iam/users/{Guid.Empty}/reset-mfa", null, [Admin, UsersManage]),
        new("list roles", HttpMethod.Get, "/api/v1/iam/roles", null, [RolesManage]),
        new("get role", HttpMethod.Get, $"/api/v1/iam/roles/{Guid.Empty}", null, [RolesManage]),
        new("role templates", HttpMethod.Get, "/api/v1/iam/role-templates", null, [RolesManage]),
        new("create role", HttpMethod.Post, "/api/v1/iam/roles", new { nameEn = "", nameAr = "" }, [RolesManage]),
        new("preview role", HttpMethod.Post, $"/api/v1/iam/roles/{Guid.Empty}/preview", new Dictionary<string, string>(), [RolesManage]),
        new("update role", HttpMethod.Put, $"/api/v1/iam/roles/{Guid.Empty}", new { nameEn = "", nameAr = "" }, [RolesManage]),
        new("reset role", HttpMethod.Post, $"/api/v1/iam/roles/{Guid.Empty}/reset-to-template", null, [RolesManage]),
        new("delete role", HttpMethod.Delete, $"/api/v1/iam/roles/{Guid.Empty}", null, [RolesManage]),
        new("permission catalogue", HttpMethod.Get, "/api/v1/iam/permissions", null, [Admin, RolesManage, UsersManage]),
        new("get sod", HttpMethod.Get, "/api/v1/iam/sod-policy", null, [Sod, RolesManage, Admin]),
        new("save sod", HttpMethod.Put, "/api/v1/iam/sod-policy", new { blockSelfApproval = false }, [Sod]),
        new("get security", HttpMethod.Get, "/api/v1/iam/security-policy", null, [Admin, Security]),
        new("save security", HttpMethod.Put, "/api/v1/iam/security-policy", new { pwMinLength = 12 }, [Admin, Security], "\"v0\""),
        new("list idps", HttpMethod.Get, "/api/v1/iam/idps", null, [Admin, Security]),
        new("create idp", HttpMethod.Post, "/api/v1/iam/idps", new { kind = "none", displayName = "" }, [Admin, Security]),
        new("update idp", HttpMethod.Put, $"/api/v1/iam/idps/{Guid.Empty}", new { kind = "none", displayName = "" }, [Admin, Security]),
        new("disable idp", HttpMethod.Post, $"/api/v1/iam/idps/{Guid.Empty}/disable", null, [Admin, Security]),
    ];

    private static async Task<HttpResponseMessage> SendAsync(HttpClient c, Probe p)
    {
        var req = new HttpRequestMessage(p.Method, p.Path);
        if (p.Body is not null) req.Content = JsonContent.Create(p.Body);
        if (p.IfMatch is not null) req.Headers.TryAddWithoutValidation("If-Match", p.IfMatch);
        return await c.SendAsync(req);
    }

    private static async Task<HashSet<string>> PermissionsAsync(HttpClient c) =>
        (await c.GetFromJsonAsync<JsonElement>("/api/v1/me")).GetProperty("permissions").EnumerateObject().Select(p => p.Name).ToHashSet();

    private static async Task<List<string>> SweepAsync(HttpClient c, string who)
    {
        var granted = await PermissionsAsync(c);
        var failures = new List<string>();
        foreach (var p in Probes)
        {
            var res = await SendAsync(c, p);
            var allowed = p.AnyOf.Any(granted.Contains);
            var forbidden = res.StatusCode == HttpStatusCode.Forbidden;
            if (allowed == forbidden || (int)res.StatusCode >= 500)
                failures.Add($"{who} · {p.Name}: {(int)res.StatusCode} (allowed={allowed})");
        }
        return failures;
    }

    [Fact]
    public async Task Every_template_gets_403_exactly_when_it_lacks_the_permission()
    {
        var failures = new List<string>();
        foreach (var t in Templates) failures.AddRange(await SweepAsync(f.Client("test-b", "u01", roles: t), t));
        Assert.Empty(failures);
    }

    [Fact]
    public async Task A_custom_role_with_one_permission_opens_only_its_endpoints()
    {
        var admin = f.Client("test-b", "u09");
        var created = await admin.PostAsJsonAsync("/api/v1/iam/roles", new
        {
            nameEn = "Security officers", nameAr = "مسؤولو الأمن",
            permissions = new Dictionary<string, string> { ["security.manage"] = "all" },
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var roleId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();
        var user = (await admin.GetFromJsonAsync<JsonElement>("/api/v1/iam/users?q=u07@test-b")).GetProperty("items")[0];
        var userId = user.GetProperty("id").GetString();
        var original = user.GetProperty("roles").EnumerateArray().Select(r => r.GetProperty("id").GetString()).ToArray();
        (await admin.PatchAsJsonAsync($"/api/v1/iam/users/{userId}", new { roles = new[] { roleId } })).EnsureSuccessStatusCode();
        try
        {
            var officer = f.Client("test-b", "u07");
            var perms = await PermissionsAsync(officer);
            Assert.Contains("security.manage", perms);
            Assert.DoesNotContain("config.org", perms);
            Assert.Empty(await SweepAsync(officer, "custom"));
            Assert.Equal(HttpStatusCode.OK, (await officer.GetAsync("/api/v1/iam/idps")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await officer.GetAsync("/api/v1/iam/users")).StatusCode);
        }
        finally
        {
            (await admin.PatchAsJsonAsync($"/api/v1/iam/users/{userId}", new { roles = original })).EnsureSuccessStatusCode();
            (await admin.DeleteAsync($"/api/v1/iam/roles/{roleId}")).EnsureSuccessStatusCode();
        }
    }

    // ── Audit: exactly one event per sensitive action ──

    private Task<long> AuditCount(string action, string? objectId = null, Guid? tenant = null) =>
        f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE tenant_id = '{tenant ?? f.TestB.Id}' AND action = '{action}'"
            + (objectId is null ? "" : $" AND object_id = '{objectId}'"));

    [Fact]
    public async Task User_actions_write_one_audit_event_each()
    {
        var admin = f.Client(user: "u09");
        var unit = (await admin.GetFromJsonAsync<JsonElement>("/api/v1/iam/org-units"))[0].GetProperty("code").GetString();
        var invited = await admin.PostAsJsonAsync("/api/v1/iam/users/invitations", new
        {
            nameEn = "Audit Probe", email = $"audit.probe.{Guid.NewGuid():N}@nour.example", orgUnitCode = unit,
        });
        Assert.Equal(HttpStatusCode.Created, invited.StatusCode);
        var id = (await invited.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        Assert.Equal(1, await AuditCount("iam.user.invited", id, f.Nour.Id));

        (await admin.PostAsync($"/api/v1/iam/users/{id}/suspend", null)).EnsureSuccessStatusCode();
        Assert.Equal(1, await AuditCount("iam.user.updated", id, f.Nour.Id));
        (await admin.PostAsync($"/api/v1/iam/users/{id}/reset-mfa", null)).EnsureSuccessStatusCode();
        Assert.Equal(1, await AuditCount("iam.user.mfa_reset", id, f.Nour.Id));
    }

    [Fact]
    public async Task Invitation_sets_up_the_local_account_and_reset_mfa_reaches_the_identity_provider()
    {
        var admin = f.Client(user: "u09");
        var unit = (await admin.GetFromJsonAsync<JsonElement>("/api/v1/iam/org-units"))[0].GetProperty("code").GetString();
        var email = $"ahmed.alsalem.{Guid.NewGuid():N}@nour.example";

        // Keycloak down: nothing is saved, so the admin can simply retry.
        f.IdentityAdmin.Refuse = true;
        try
        {
            var refused = await admin.PostAsJsonAsync("/api/v1/iam/users/invitations", new { nameEn = "Ahmed Al-Salem", email, orgUnitCode = unit });
            Assert.Equal(HttpStatusCode.BadGateway, refused.StatusCode);
        }
        finally { f.IdentityAdmin.Refuse = false; }
        Assert.Equal(0, await f.ScalarAsync($"SELECT count(*) FROM iam.\"user\" WHERE email = '{email}'", f.Nour.Id));

        var invited = await admin.PostAsJsonAsync("/api/v1/iam/users/invitations", new { nameEn = "Ahmed Al-Salem", email, orgUnitCode = unit });
        Assert.Equal(HttpStatusCode.Created, invited.StatusCode);
        var user = await invited.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invited", user.GetProperty("status").GetString());
        Assert.Contains(f.IdentityAdmin.Calls, c => c.StartsWith($"invite:{email}:Ahmed|Al-Salem:", StringComparison.Ordinal));

        var id = user.GetProperty("id").GetString()!;
        (await admin.PostAsync($"/api/v1/iam/users/{id}/reset-mfa", null)).EnsureSuccessStatusCode();
        Assert.Contains($"mfa-reset:{email}", f.IdentityAdmin.Calls);

        // An account another organization also uses is refused (one realm serves every tenant).
        f.IdentityAdmin.SharedAccounts.Add(email);
        var shared = await admin.PostAsync($"/api/v1/iam/users/{id}/reset-mfa", null);
        Assert.Equal(HttpStatusCode.Conflict, shared.StatusCode);
        Assert.Equal("mfa_shared_account", (await shared.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

        // An SSO user's second factor belongs to their IdP: refused with a clear code, nothing sent to Keycloak.
        var sso = (await admin.GetFromJsonAsync<JsonElement>("/api/v1/iam/users?source=sso&limit=1")).GetProperty("items")[0];
        var before = f.IdentityAdmin.Calls.Count;
        var refusedSso = await admin.PostAsync($"/api/v1/iam/users/{sso.GetProperty("id").GetString()}/reset-mfa", null);
        Assert.Equal((HttpStatusCode)422, refusedSso.StatusCode);
        Assert.Equal("mfa_managed_by_idp", (await refusedSso.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(before, f.IdentityAdmin.Calls.Count);
    }

    [Fact]
    public async Task Role_policy_and_idp_changes_write_one_audit_event_each()
    {
        var admin = f.Client("test-b", "u09");
        var created = await admin.PostAsJsonAsync("/api/v1/iam/roles", new
        {
            nameEn = "Audit probe role", nameAr = "دور اختبار التدقيق", permissions = new Dictionary<string, string> { ["self.service"] = "all" },
        });
        var role = await created.Content.ReadFromJsonAsync<JsonElement>();
        var roleId = role.GetProperty("id").GetString()!;
        Assert.Equal(1, await AuditCount("iam.role.created", roleId));
        (await admin.PutAsJsonAsync($"/api/v1/iam/roles/{roleId}", new
        {
            nameEn = "Audit probe role", nameAr = "دور اختبار التدقيق",
            permissions = new Dictionary<string, string> { ["self.service"] = "all", ["rpt.view"] = "own" },
        })).EnsureSuccessStatusCode();
        Assert.Equal(1, await AuditCount("iam.role.updated", roleId));
        (await admin.DeleteAsync($"/api/v1/iam/roles/{roleId}")).EnsureSuccessStatusCode();
        Assert.Equal(1, await AuditCount("iam.role.deleted", roleId));

        var before = await AuditCount("iam.security_policy.changed");
        var get = await admin.GetAsync("/api/v1/iam/security-policy");
        var policy = await get.Content.ReadFromJsonAsync<JsonElement>();
        var body = new
        {
            pwMinLength = policy.GetProperty("pwMinLength").GetInt32(), lockoutAttempts = policy.GetProperty("lockoutAttempts").GetInt32(),
            mfaRequiredLocal = policy.GetProperty("mfaRequiredLocal").GetBoolean(), mfaRequiredExternal = policy.GetProperty("mfaRequiredExternal").GetBoolean(),
            blockReusedPasswords = policy.GetProperty("blockReusedPasswords").GetBoolean(), notifyNewDevice = !policy.GetProperty("notifyNewDevice").GetBoolean(),
            sessionTimeoutMin = policy.GetProperty("sessionTimeoutMin").GetInt32(), maxConcurrentSessions = policy.GetProperty("maxConcurrentSessions").GetInt32(),
            ipAllowlist = string.Join('\n', policy.GetProperty("ipAllowlist").EnumerateArray().Select(x => x.GetString())),
            localAccountsEnabled = policy.GetProperty("localAccountsEnabled").GetBoolean(),
        };
        var put = new HttpRequestMessage(HttpMethod.Put, "/api/v1/iam/security-policy") { Content = JsonContent.Create(body) };
        put.Headers.TryAddWithoutValidation("If-Match", get.Headers.ETag!.Tag);
        var saved = await admin.SendAsync(put);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(before + 1, await AuditCount("iam.security_policy.changed"));
        var restore = new HttpRequestMessage(HttpMethod.Put, "/api/v1/iam/security-policy")
        { Content = JsonContent.Create(body with { notifyNewDevice = !body.notifyNewDevice }) };
        restore.Headers.TryAddWithoutValidation("If-Match", saved.Headers.ETag!.Tag);
        (await admin.SendAsync(restore)).EnsureSuccessStatusCode();

        var idp = await admin.PostAsJsonAsync("/api/v1/iam/idps", new
        {
            kind = "oidc", displayName = "Audit IdP", discoveryUrl = "https://audit.test/.well-known/openid-configuration", clientId = "epms",
            keycloakAlias = $"audit-{Guid.NewGuid():N}"[..14], withScim = false,
        });
        Assert.Equal(HttpStatusCode.Created, idp.StatusCode);
        var idpId = (await idp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        Assert.Equal(1, await AuditCount("iam.idp.created", idpId));
        (await admin.PostAsync($"/api/v1/iam/idps/{idpId}/disable", null)).EnsureSuccessStatusCode();
        Assert.Equal(1, await AuditCount("iam.idp.disabled", idpId));
    }

    // ── Sign-in, sign-out, failed sign-in and session revoke (through the BFF) ──

    private HttpClient Anon(string? cookie = null)
    {
        var c = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("http://nour.localhost"), AllowAutoRedirect = false, HandleCookies = false });
        if (cookie is not null) c.DefaultRequestHeaders.Add("Cookie", cookie);
        return c;
    }

    private async Task<(string Location, string? Cookie)> LoginAsync(string code)
    {
        var c = Anon();
        var start = await c.GetAsync("/bff/login?returnUrl=%2F");
        var state = HttpUtility.ParseQueryString(start.Headers.Location!.Query)["state"];
        var cb = await c.GetAsync($"/bff/callback?code={code}&state={state}");
        var cookie = cb.Headers.TryGetValues("Set-Cookie", out var v) ? v.FirstOrDefault(x => x.StartsWith("epms_sid=", StringComparison.Ordinal)) : null;
        return (cb.Headers.Location!.OriginalString, cookie?.Split(';')[0]);
    }

    [Fact]
    public async Task Sign_in_sign_out_failure_and_revoke_write_one_audit_event_each()
    {
        var nour = f.Nour.Id;
        var code = FakeOidcClient.Code("kc-u02", "khalid.alotaibi@nour.example", "nour");

        var logins = await AuditCount("auth.login", tenant: nour);
        var (_, a) = await LoginAsync(code);
        Assert.Equal(logins + 1, await AuditCount("auth.login", tenant: nour));
        var (_, b) = await LoginAsync(code);

        var failed = await AuditCount("auth.login_failed", tenant: nour);
        Assert.Equal("/login?error=tenant_mismatch", (await LoginAsync(FakeOidcClient.Code("kc-z", "khalid.alotaibi@nour.example", "test-b"))).Location);
        Assert.Equal(failed + 1, await AuditCount("auth.login_failed", tenant: nour));

        var ca = Anon(a!);
        var me = await ca.GetFromJsonAsync<JsonElement>("/api/v1/me");
        var csrf = me.GetProperty("csrfToken").GetString();
        var sessions = await ca.GetFromJsonAsync<JsonElement>("/api/v1/me/sessions");
        var other = sessions.EnumerateArray().First(s => !s.GetProperty("current").GetBoolean()).GetProperty("id").GetString()!;
        var revoke = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/me/sessions/{other}");
        revoke.Headers.Add("X-CSRF-Token", csrf);
        Assert.Equal(HttpStatusCode.NoContent, (await ca.SendAsync(revoke)).StatusCode);
        Assert.Equal(1, await AuditCount("auth.session_revoked", other, nour));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anon(b!).GetAsync("/api/v1/me")).StatusCode);

        var logouts = await AuditCount("auth.logout", tenant: nour);
        Assert.Equal(HttpStatusCode.OK, (await ca.PostAsync("/bff/logout", null)).StatusCode);
        Assert.Equal(logouts + 1, await AuditCount("auth.logout", tenant: nour));
    }

    [Fact]
    public async Task Sign_in_logs_carry_no_email_or_name()
    {
        var (_, cookie) = await LoginAsync(FakeOidcClient.Code("kc-u07", "lina.haddad@nour.example", "nour"));
        var me = await Anon(cookie!).GetFromJsonAsync<JsonElement>("/api/v1/me");
        var email = me.GetProperty("user").GetProperty("email").GetString()!;
        var name = me.GetProperty("displayName").GetString()!;
        var leaks = f.Logs.Events.Where(e => e.Json.Contains(email, StringComparison.OrdinalIgnoreCase) || e.Json.Contains(name, StringComparison.Ordinal)).ToList();
        Assert.Empty(leaks);
    }

    [Fact]
    public async Task Identity_fields_of_idp_managed_users_are_read_only()
    {
        var admin = f.Client(user: "u09");
        var page = await admin.GetFromJsonAsync<JsonElement>("/api/v1/iam/users?source=sso,scim,hr&limit=1");
        var u = page.GetProperty("items")[0];
        var res = await admin.PatchAsJsonAsync($"/api/v1/iam/users/{u.GetProperty("id").GetString()}", new { nameEn = "Someone Else" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, res.StatusCode);
        Assert.Equal("managed_by_idp", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Template_roles_match_the_checked_in_permission_matrix()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "packages", "permissions", "role-templates.json"))) dir = dir.Parent;
        Assert.NotNull(dir);
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir!.FullName, "packages", "permissions", "role-templates.json")));
        var expected = doc.RootElement.GetProperty("templates").EnumerateObject()
            .ToDictionary(t => t.Name, t => t.Value.EnumerateObject().ToDictionary(g => g.Name, g => g.Value.GetString()));

        var api = await f.Client(user: "u09").GetFromJsonAsync<JsonElement>("/api/v1/iam/role-templates");
        var actual = api.EnumerateArray().ToDictionary(t => t.GetProperty("key").GetString()!,
            t => t.GetProperty("permissions").EnumerateObject().ToDictionary(g => g.Name, g => g.Value.GetString()));
        Assert.Equal(expected.Keys.Order(), actual.Keys.Order());
        foreach (var (key, grants) in expected) Assert.Equal(grants.OrderBy(g => g.Key), actual[key].OrderBy(g => g.Key));

        var roles = await f.Client(user: "u09").GetFromJsonAsync<JsonElement>("/api/v1/iam/roles");
        foreach (var r in roles.EnumerateArray().Where(r => r.GetProperty("templateKey").ValueKind == JsonValueKind.String && !r.GetProperty("differsFromTemplate").GetBoolean()))
        {
            var grants = r.GetProperty("permissions").EnumerateObject().ToDictionary(g => g.Name, g => g.Value.GetString());
            Assert.Equal(expected[r.GetProperty("templateKey").GetString()!].OrderBy(g => g.Key), grants.OrderBy(g => g.Key));
        }
    }

    [Fact]
    public async Task Policy_and_idp_changes_reach_keycloak_and_roll_back_when_keycloak_refuses()
    {
        var admin = f.Client("test-b", "u09");
        async Task<HttpResponseMessage> SaveAsync(int timeout)
        {
            var get = await admin.GetAsync("/api/v1/iam/security-policy");
            var p = await get.Content.ReadFromJsonAsync<JsonElement>();
            var req = new HttpRequestMessage(HttpMethod.Put, "/api/v1/iam/security-policy")
            {
                Content = JsonContent.Create(new
                {
                    pwMinLength = p.GetProperty("pwMinLength").GetInt32(), lockoutAttempts = p.GetProperty("lockoutAttempts").GetInt32(),
                    mfaRequiredLocal = true, mfaRequiredExternal = p.GetProperty("mfaRequiredExternal").GetBoolean(),
                    blockReusedPasswords = p.GetProperty("blockReusedPasswords").GetBoolean(), notifyNewDevice = p.GetProperty("notifyNewDevice").GetBoolean(),
                    sessionTimeoutMin = timeout, maxConcurrentSessions = p.GetProperty("maxConcurrentSessions").GetInt32(), ipAllowlist = "",
                }),
            };
            req.Headers.TryAddWithoutValidation("If-Match", get.Headers.ETag!.Tag);
            return await admin.SendAsync(req);
        }

        var original = (await admin.GetFromJsonAsync<JsonElement>("/api/v1/iam/security-policy")).GetProperty("sessionTimeoutMin").GetInt32();
        var other = original == 60 ? 120 : 60;
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(other)).StatusCode);
        Assert.Contains(f.IdentityAdmin.Calls, c => c.StartsWith("policy:", StringComparison.Ordinal) && c.Contains(":mfa=True:", StringComparison.Ordinal));

        f.IdentityAdmin.Refuse = true;
        try
        {
            var refused = await SaveAsync(original);
            Assert.Equal(HttpStatusCode.BadGateway, refused.StatusCode);
            Assert.Equal("identity_provider_unavailable", (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            Assert.Equal(other, (await admin.GetFromJsonAsync<JsonElement>("/api/v1/iam/security-policy")).GetProperty("sessionTimeoutMin").GetInt32());
            var idps = (await admin.GetFromJsonAsync<JsonElement>("/api/v1/iam/idps")).GetArrayLength();
            var idp = await admin.PostAsJsonAsync("/api/v1/iam/idps", new
            {
                kind = "oidc", displayName = "Refused IdP", discoveryUrl = "https://refused.test/.well-known/openid-configuration", clientId = "epms",
            });
            Assert.Equal(HttpStatusCode.BadGateway, idp.StatusCode);
            Assert.Equal(idps, (await admin.GetFromJsonAsync<JsonElement>("/api/v1/iam/idps")).GetArrayLength());
        }
        finally { f.IdentityAdmin.Refuse = false; }
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(original)).StatusCode);
    }
}
