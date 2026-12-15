using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Epms.Kernel.Tests.Integration;

/// <summary>M01 BFF: code + PKCE login, session cookie, CSRF, logout, eviction, tenant checks, JIT and the IP allow-list.</summary>
[Collection("epms")]
public sealed class BffTests(EpmsFixture f)
{
    private HttpClient Anon(string tenant = "nour", string? forwardedFor = null)
    {
        var c = f.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri($"http://{tenant}.localhost"), AllowAutoRedirect = false, HandleCookies = false });
        if (forwardedFor is not null) c.DefaultRequestHeaders.Add("X-Forwarded-For", forwardedFor);
        return c;
    }

    /// <summary>Runs /bff/login → (fake IdP) → /bff/callback. Returns the redirect and the session cookie, if any.</summary>
    private async Task<(string Location, string? Cookie)> LoginAsync(string code, string tenant = "nour", string? returnUrl = "/library")
    {
        var c = Anon(tenant);
        var start = await c.GetAsync($"/bff/login?returnUrl={Uri.EscapeDataString(returnUrl ?? "")}");
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        var auth = start.Headers.Location!;
        var q = HttpUtility.ParseQueryString(auth.Query);
        Assert.False(string.IsNullOrEmpty(q["code_challenge"]));
        var cb = await c.GetAsync($"/bff/callback?code={code}&state={q["state"]}");
        Assert.Equal(HttpStatusCode.Redirect, cb.StatusCode);
        var cookie = cb.Headers.TryGetValues("Set-Cookie", out var v) ? v.FirstOrDefault(x => x.StartsWith("epms_sid=", StringComparison.Ordinal)) : null;
        return (cb.Headers.Location!.OriginalString, cookie?.Split(';')[0]);
    }

    private HttpClient WithCookie(string cookie, string tenant = "nour")
    {
        var c = Anon(tenant);
        c.DefaultRequestHeaders.Add("Cookie", cookie);
        return c;
    }

    private static async Task<string> Code(HttpResponseMessage res) =>
        (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;

    [Fact]
    public async Task Login_options_are_public_and_show_the_tenant()
    {
        var o = await Anon().GetFromJsonAsync<JsonElement>("/bff/login-options");
        Assert.Equal("Nour Holding Co.", o.GetProperty("nameEn").GetString());
        Assert.True(o.GetProperty("ssoConfigured").GetBoolean());
        Assert.True(o.GetProperty("localAccounts").GetBoolean());
    }

    [Fact]
    public async Task Local_login_creates_a_session_cookie_and_csrf_protects_mutations()
    {
        var (location, cookie) = await LoginAsync(FakeOidcClient.Code("kc-u05", "reem.aldosari@nour.example", "nour"));
        Assert.Equal("/library", location);
        Assert.NotNull(cookie);

        var c = WithCookie(cookie!);
        var me = await c.GetFromJsonAsync<JsonElement>("/api/v1/me");
        Assert.Equal("Reem Al-Dosari", me.GetProperty("displayName").GetString());
        Assert.Equal("local", me.GetProperty("authMethod").GetString());
        var csrf = me.GetProperty("csrfToken").GetString();
        Assert.False(string.IsNullOrEmpty(csrf));

        var noCsrf = await c.PatchAsJsonAsync("/api/v1/me/preferences", new { calendarPref = "both" });
        Assert.Equal(HttpStatusCode.Forbidden, noCsrf.StatusCode);
        Assert.Equal("csrf_failed", await Code(noCsrf));

        var req = new HttpRequestMessage(HttpMethod.Patch, "/api/v1/me/preferences") { Content = JsonContent.Create(new { calendarPref = "both" }) };
        req.Headers.Add("X-CSRF-Token", csrf);
        Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(req)).StatusCode);

        var sessions = await c.GetFromJsonAsync<JsonElement>("/api/v1/me/sessions");
        Assert.Contains(sessions.EnumerateArray(), s => s.GetProperty("current").GetBoolean());
    }

    [Fact]
    public async Task Logout_ends_the_session_and_revokes_the_refresh_token()
    {
        var code = FakeOidcClient.Code("kc-u04", "faisal.alshehri@nour.example", "nour");
        var (_, cookie) = await LoginAsync(code);
        var c = WithCookie(cookie!);
        var res = await c.PostAsync("/bff/logout", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.StartsWith("https://idp.test/logout", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("logoutUrl").GetString());
        var oidc = (FakeOidcClient)f.Services.GetRequiredService<Epms.Modules.Iam.Infrastructure.OidcClient>();
        Assert.Contains("refresh-" + code[..8], oidc.Revoked);

        var after = await c.GetAsync("/api/v1/me");
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        Assert.Equal("session_expired", await Code(after));
    }

    [Fact]
    public async Task Sign_in_replaces_the_session_the_browser_already_had()
    {
        // FS-M01-5: a sign-out that never reached the server leaves the old cookie; the next sign-in must end that session.
        var (_, reem) = await LoginAsync(FakeOidcClient.Code("kc-u05", "reem.aldosari@nour.example", "nour"));
        var c = WithCookie(reem!);
        var start = await c.GetAsync("/bff/login?returnUrl=%2F");
        var state = HttpUtility.ParseQueryString(start.Headers.Location!.Query)["state"];
        var cb = await c.GetAsync($"/bff/callback?code={FakeOidcClient.Code("kc-u03", "noura.alharbi@nour.example", "nour")}&state={state}");
        var noura = cb.Headers.GetValues("Set-Cookie").First(x => x.StartsWith("epms_sid=", StringComparison.Ordinal)).Split(';')[0];
        Assert.NotEqual(reem, noura);

        var old = await WithCookie(reem!).GetAsync("/api/v1/me");
        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        var me = await WithCookie(noura).GetFromJsonAsync<JsonElement>("/api/v1/me");
        Assert.Equal("Noura Al-Harbi", me.GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task Idp_answering_for_another_account_than_the_typed_email_forces_a_fresh_sign_in()
    {
        // FS-M01-5: Keycloak still had Reem's sign-in and ignored the typed e-mail; the BFF must not open Reem's session.
        var c = Anon();
        var start = await c.GetAsync("/bff/login?returnUrl=%2Ftasks&loginHint=noura.alharbi%40nour.example");
        var q = HttpUtility.ParseQueryString(start.Headers.Location!.Query);
        Assert.True(string.IsNullOrEmpty(q["prompt"]));
        var cb = await c.GetAsync($"/bff/callback?code={FakeOidcClient.Code("kc-u05", "reem.aldosari@nour.example", "nour")}&state={q["state"]}");
        Assert.Equal(HttpStatusCode.Redirect, cb.StatusCode);
        Assert.False(cb.Headers.TryGetValues("Set-Cookie", out var none) && none.Any(x => x.StartsWith("epms_sid=", StringComparison.Ordinal)));
        var retry = HttpUtility.ParseQueryString(cb.Headers.Location!.Query);
        Assert.StartsWith("https://idp.test/auth", cb.Headers.Location!.OriginalString);
        Assert.Equal("login", retry["prompt"]);
        Assert.Equal("noura.alharbi@nour.example", retry["login_hint"]);

        // The IdP now asked for credentials; whoever signs in is accepted.
        var cb2 = await c.GetAsync($"/bff/callback?code={FakeOidcClient.Code("kc-u03", "noura.alharbi@nour.example", "nour")}&state={retry["state"]}");
        Assert.Equal("/tasks", cb2.Headers.Location!.OriginalString);
        var cookie = cb2.Headers.GetValues("Set-Cookie").First(x => x.StartsWith("epms_sid=", StringComparison.Ordinal)).Split(';')[0];
        var me = await WithCookie(cookie).GetFromJsonAsync<JsonElement>("/api/v1/me");
        Assert.Equal("Noura Al-Harbi", me.GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task Logout_after_the_app_session_ended_still_ends_the_idp_session()
    {
        // A cookie whose session is already gone (expired, ended elsewhere): the IdP session is ended too.
        var res = await WithCookie($"epms_sid={Guid.NewGuid()}").PostAsync("/bff/logout", null);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.StartsWith("https://idp.test/logout?client_id=", (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("logoutUrl").GetString());
        // No session cookie at all (dev identities): nothing to end, straight to the sign-in page.
        var none = await Anon().PostAsync("/bff/logout", null);
        Assert.Equal("/login?signedOut=1", (await none.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("logoutUrl").GetString());
    }

    [Fact]
    public async Task Fourth_session_signs_out_the_oldest_device()
    {
        var code = FakeOidcClient.Code("kc-u03", "noura.alharbi@nour.example", "nour");
        var first = (await LoginAsync(code)).Cookie!;
        for (var i = 0; i < 3; i++) await LoginAsync(code);
        var res = await WithCookie(first).GetAsync("/api/v1/me");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        Assert.Equal("signed_out_elsewhere", await Code(res));
    }

    [Fact]
    public async Task Tenant_mismatch_unknown_users_and_idp_errors_are_refused()
    {
        Assert.Equal("/login?error=tenant_mismatch", (await LoginAsync(FakeOidcClient.Code("kc-x", "reem.aldosari@nour.example", "test-b"))).Location);
        Assert.Equal("/login?error=unknown_user", (await LoginAsync(FakeOidcClient.Code("kc-y", "stranger@else.example", "nour"))).Location);
        Assert.Equal("/login?error=idp_error", (await LoginAsync("bad")).Location);
        var replay = await Anon().GetAsync("/bff/callback?code=x&state=not-a-state");
        Assert.Equal("/login?error=login_expired", replay.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Return_url_must_be_same_origin()
    {
        var (location, _) = await LoginAsync(FakeOidcClient.Code("kc-u06", "omar.alzahrani@nour.example", "nour"), returnUrl: "//evil.example/x");
        Assert.Equal("/", location);
    }

    [Fact]
    public async Task Suspended_users_cannot_sign_in()
    {
        var admin = f.Client("test-b", "u09");
        var page = await admin.GetFromJsonAsync<JsonElement>("/api/v1/iam/users?q=u08@test-b");
        var id = page.GetProperty("items")[0].GetProperty("id").GetString();
        (await admin.PostAsync($"/api/v1/iam/users/{id}/suspend", null)).EnsureSuccessStatusCode();
        try
        {
            Assert.Equal("/login?error=account_inactive", (await LoginAsync(FakeOidcClient.Code("kc-tb-u08", "u08@test-b.example", "test-b"), "test-b")).Location);
        }
        finally { (await admin.PostAsync($"/api/v1/iam/users/{id}/reactivate", null)).EnsureSuccessStatusCode(); }
    }

    [Fact]
    public async Task Sso_users_are_provisioned_just_in_time_with_mapped_roles()
    {
        var admin = f.Client("test-b", "u09");
        var roles = await admin.GetFromJsonAsync<JsonElement>("/api/v1/iam/roles");
        var auditorRole = roles.EnumerateArray().First(r => r.GetProperty("permissions").TryGetProperty("audit.view", out _)
            && !r.GetProperty("permissions").TryGetProperty("config.org", out _));
        var idp = await admin.PostAsJsonAsync("/api/v1/iam/idps", new
        {
            kind = "oidc", displayName = "Okta (test)", discoveryUrl = "https://okta.test/.well-known/openid-configuration", clientId = "epms",
            keycloakAlias = "okta-test", withScim = false,
            groupRoleMappings = new[] { new { group = "auditors", roleId = auditorRole.GetProperty("id").GetString() } },
        });
        Assert.Equal(HttpStatusCode.Created, idp.StatusCode);

        var opts = await Anon("test-b").GetFromJsonAsync<JsonElement>("/bff/login-options");
        Assert.Contains(opts.GetProperty("providers").EnumerateArray(), p => p.GetProperty("alias").GetString() == "okta-test");

        var (location, cookie) = await LoginAsync(FakeOidcClient.Code("okta-123", "new.auditor@test-b.example", "test-b", "okta-test", "New Auditor", "/auditors"), "test-b", "/");
        Assert.Equal("/", location);
        var me = await WithCookie(cookie!, "test-b").GetFromJsonAsync<JsonElement>("/api/v1/me");
        Assert.Equal("New Auditor", me.GetProperty("displayName").GetString());
        Assert.Equal("sso", me.GetProperty("authMethod").GetString());
        Assert.True(me.GetProperty("permissions").TryGetProperty("audit.view", out _));
        Assert.True(me.GetProperty("user").GetProperty("managedByIdp").GetBoolean());
    }

    [Fact]
    public async Task Ip_allow_list_blocks_other_networks_and_refuses_self_lockout()
    {
        var admin = f.Client("test-b", "u09");
        admin.DefaultRequestHeaders.Add("X-Forwarded-For", "198.51.100.7");
        var get = await admin.GetAsync("/api/v1/iam/security-policy");
        var body = new
        {
            pwMinLength = 12, lockoutAttempts = 5, mfaRequiredLocal = true, mfaRequiredExternal = true, blockReusedPasswords = true,
            notifyNewDevice = true, sessionTimeoutMin = 30, maxConcurrentSessions = 3, ipAllowlist = "203.0.113.0/24",
        };
        var req = new HttpRequestMessage(HttpMethod.Put, "/api/v1/iam/security-policy") { Content = JsonContent.Create(body) };
        req.Headers.TryAddWithoutValidation("If-Match", get.Headers.ETag!.Tag);
        var lockout = await admin.SendAsync(req);
        Assert.Equal((HttpStatusCode)422, lockout.StatusCode);
        Assert.Equal("ip_lockout", await Code(lockout));

        // An admin inside the range saves it; callers outside are then refused.
        var inside = f.Client("test-b", "u09");
        inside.DefaultRequestHeaders.Add("X-Forwarded-For", "203.0.113.9");
        var req2 = new HttpRequestMessage(HttpMethod.Put, "/api/v1/iam/security-policy") { Content = JsonContent.Create(body) };
        req2.Headers.TryAddWithoutValidation("If-Match", get.Headers.ETag!.Tag);
        var saved = await inside.SendAsync(req2);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        try
        {
            var outside = f.Client("test-b", "u01");
            outside.DefaultRequestHeaders.Add("X-Forwarded-For", "198.51.100.7");
            var blocked = await outside.GetAsync("/api/v1/me");
            Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
            Assert.Equal("ip_not_allowed", await Code(blocked));
            Assert.Equal(HttpStatusCode.OK, (await inside.GetAsync("/api/v1/me")).StatusCode);
        }
        finally
        {
            await using var c = new NpgsqlConnection(f.SuperConnectionString);
            await c.OpenAsync();
            await using var cmd = new NpgsqlCommand($"UPDATE iam.security_policy SET ip_allowlist = '{{}}' WHERE tenant_id = '{f.TestB.Id}'", c);
            await cmd.ExecuteNonQueryAsync();
            await using var scope = await f.TenantScope(f.TestB);
            await scope.ServiceProvider.GetRequiredService<Epms.Kernel.Api.ITenantCache>().RemoveAsync("iam:ipallow");
        }
    }

    [Fact]
    public async Task Keycloak_continues_in_the_language_picked_in_the_app()
    {
        var start = await Anon().GetAsync("/bff/login?returnUrl=%2F&lang=ar");
        Assert.Equal("ar", HttpUtility.ParseQueryString(start.Headers.Location!.Query)["ui_locales"]);
    }
}
