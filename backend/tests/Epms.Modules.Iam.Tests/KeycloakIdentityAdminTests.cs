using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Epms.Kernel.Tenancy;
using Epms.Modules.Iam.Application;
using Epms.Modules.Iam.Domain;
using Epms.Modules.Iam.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Epms.Modules.Iam.Tests;

/// <summary>What the Keycloak admin sync sends, against a scripted Keycloak.</summary>
public sealed class KeycloakIdentityAdminTests
{
    private sealed class FakeKeycloak : HttpMessageHandler
    {
        public List<(string Method, string Path, JsonNode? Body)> Requests { get; } = [];
        public List<string> Urls { get; } = [];
        public HashSet<string> KnownIdps { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var path = req.RequestUri!.AbsolutePath;
            var text = req.Content is null ? null : await req.Content.ReadAsStringAsync(ct);
            JsonNode? body = null;
            if (!string.IsNullOrEmpty(text) && (text.TrimStart().StartsWith('{') || text.TrimStart().StartsWith('['))) body = JsonNode.Parse(text);
            Requests.Add((req.Method.Method, path, body));
            Urls.Add($"{req.Method.Method} {req.RequestUri.PathAndQuery}");
            if (req.Method == HttpMethod.Post && path.EndsWith("/users", StringComparison.Ordinal))
            {
                var created = new HttpResponseMessage(HttpStatusCode.Created);
                created.Headers.Location = new Uri($"http://kc:8080/admin/realms/epms/users/new1");
                return created;
            }
            string? json = path switch
            {
                _ when path.EndsWith("/openid-connect/token", StringComparison.Ordinal) => """{"access_token":"t"}""",
                _ when path.EndsWith("/required-actions/CONFIGURE_TOTP", StringComparison.Ordinal) && req.Method == HttpMethod.Get =>
                    """{"alias":"CONFIGURE_TOTP","enabled":true,"defaultAction":true}""",
                _ when path.EndsWith("/users", StringComparison.Ordinal) && req.RequestUri.Query.Contains("local%40x.example") =>
                    """[{"id":"u1","requiredActions":[]}]""",
                _ when path.EndsWith("/users", StringComparison.Ordinal) && req.RequestUri.Query.Contains("otp%40x.example") =>
                    """[{"id":"u2","requiredActions":[],"attributes":{"organization":["nour"]}}]""",
                _ when path.EndsWith("/users", StringComparison.Ordinal) && req.RequestUri.Query.Contains("shared%40x.example") =>
                    """[{"id":"u3","requiredActions":[],"attributes":{"organization":["nour","acme"]}}]""",
                _ when path.EndsWith("/users", StringComparison.Ordinal) && req.RequestUri.Query.Contains("other%40x.example") =>
                    """[{"id":"u4","requiredActions":[],"attributes":{"organization":["acme"]}}]""",
                _ when path.EndsWith("/users", StringComparison.Ordinal) => "[]",
                _ when path.EndsWith("/users/u1/credentials", StringComparison.Ordinal) => """[{"type":"password"}]""",
                _ when path.EndsWith("/users/u2/credentials", StringComparison.Ordinal) => """[{"id":"c1","type":"password"},{"id":"c2","type":"otp"}]""",
                _ when path.EndsWith("/identity-provider/import-config", StringComparison.Ordinal) =>
                    """{"authorizationUrl":"https://idp.example/auth","tokenUrl":"https://idp.example/token","issuer":"https://idp.example"}""",
                _ when path.EndsWith("/mappers", StringComparison.Ordinal) && req.Method == HttpMethod.Get => "[]",
                _ when path.Contains("/identity-provider/instances/") && req.Method == HttpMethod.Get =>
                    KnownIdps.Contains(path.Split('/').Last()) ? """{"alias":"x","config":{}}""" : null,
                _ => "",
            };
            return json is null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class Factory(HttpMessageHandler h) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(h, disposeHandler: false);
    }

    private sealed class FixedTenant : ITenantContext
    {
        public TenantInfo? Tenant { get; private set; } = new(Guid.NewGuid(), "nour", "Nour", "نور", "ksa", "ent", "active", "Asia/Riyadh", "en");
        public bool HasTenant => true;
        public Guid TenantId => Tenant!.Id;
        public void Set(TenantInfo tenant) => Tenant = tenant;
    }

    private static (KeycloakIdentityAdmin Admin, FakeKeycloak Kc) Create(string? inviteRedirect = null)
    {
        var kc = new FakeKeycloak();
        var opts = Options.Create(new KeycloakAdminOptions { Url = "http://kc:8080", ClientSecret = "s", InviteRedirectUrl = inviteRedirect });
        return (new KeycloakIdentityAdmin(new Factory(kc), opts, new FixedTenant(), NullLogger<KeycloakIdentityAdmin>.Instance), kc);
    }

    private sealed class SlowKeycloak : HttpMessageHandler
    {
        // HttpClient.Timeout surfaces as a TaskCanceledException that the caller did not ask for.
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) => throw new TaskCanceledException("HttpClient.Timeout");
    }

    private sealed class DownKeycloak : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) => throw new HttpRequestException("Connection refused");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_slow_or_unreachable_keycloak_is_a_503_the_ui_can_explain_not_a_500(bool slow)
    {
        // FS-M01-4: an invitation while Keycloak was restarting failed with an unhandled TaskCanceledException (500).
        var opts = Options.Create(new KeycloakAdminOptions { Url = "http://kc:8080", ClientSecret = "s" });
        HttpMessageHandler h = slow ? new SlowKeycloak() : new DownKeycloak();
        var admin = new KeycloakIdentityAdmin(new Factory(h), opts, new FixedTenant(), NullLogger<KeycloakIdentityAdmin>.Instance);
        var e = await Assert.ThrowsAsync<Epms.Kernel.Api.EpmsProblemException>(() => admin.InviteAsync(new InviteIdentity("new@x.example", "Lina", "", "en", RequireTotp: false), default));
        Assert.Equal(503, e.Status);
        Assert.Equal("idp_unavailable", e.Code);
    }

    [Fact]
    public async Task A_cancelled_request_still_cancels()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => KeycloakIdentityAdmin.Reach<int>(() => throw new TaskCanceledException(), cts.Token));
    }

    [Fact]
    public async Task Security_policy_sets_password_policy_and_lockout_and_asks_only_local_users_without_otp_to_enrol()
    {
        var (admin, kc) = Create();
        await admin.ApplySecurityPolicyAsync(new SecurityPolicy { PwMinLength = 14, PwHistory = 10, LockoutAttempts = 7, LockoutMinutes = 20, MfaRequiredLocal = true },
            ["local@x.example", "otp@x.example", "not.in.keycloak@x.example"], default);

        var realm = kc.Requests.Single(r => r.Method == "PUT" && r.Path == "/admin/realms/epms").Body!;
        Assert.Equal("length(14) and passwordHistory(10) and notUsername and notEmail", realm["passwordPolicy"]!.GetValue<string>());
        Assert.Equal(7, realm["failureFactor"]!.GetValue<int>());
        // Lockout events are stored so EPMS can audit them (G-M01-3).
        Assert.True(realm["eventsEnabled"]!.GetValue<bool>());
        Assert.Contains("USER_DISABLED_BY_TEMPORARY_LOCKOUT", realm["enabledEventTypes"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.Equal(1200, realm["maxFailureWaitSeconds"]!.GetValue<int>());
        // Never a realm default (it would hit brokered SSO users too).
        var totp = kc.Requests.Single(r => r.Method == "PUT" && r.Path.EndsWith("/CONFIGURE_TOTP", StringComparison.Ordinal)).Body!;
        Assert.False(totp["defaultAction"]!.GetValue<bool>());
        var enrolled = kc.Requests.Where(r => r.Method == "PUT" && r.Path.Contains("/users/")).ToList();
        Assert.Equal("/admin/realms/epms/users/u1", Assert.Single(enrolled).Path);
        Assert.Equal("CONFIGURE_TOTP", enrolled[0].Body!["requiredActions"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task New_oidc_idp_is_imported_created_and_mapped_to_the_tenant()
    {
        var (admin, kc) = Create();
        var idp = new IdpConnection { Id = Guid.NewGuid(), Kind = "oidc", DisplayName = "Entra", KeycloakAlias = "oidc-1", Status = "active" };
        await admin.UpsertIdentityProviderAsync(idp, new SaveIdpRequest("oidc", "Entra", null, null, "https://idp.example/.well-known/openid-configuration",
            "epms", "secret", false, null), default);

        var created = kc.Requests.Single(r => r.Method == "POST" && r.Path == "/admin/realms/epms/identity-provider/instances").Body!;
        Assert.Equal("oidc-1", created["alias"]!.GetValue<string>());
        Assert.Equal("https://idp.example/token", created["config"]!["tokenUrl"]!.GetValue<string>());
        Assert.Equal("secret", created["config"]!["clientSecret"]!.GetValue<string>());
        var mappers = kc.Requests.Where(r => r.Method == "POST" && r.Path.EndsWith("/oidc-1/mappers", StringComparison.Ordinal)).Select(r => r.Body!).ToList();
        Assert.Equal("nour", mappers.Single(m => m["name"]!.GetValue<string>() == "organization")["config"]!["attribute.value"]!.GetValue<string>());
        Assert.Equal("idp_groups", mappers.Single(m => m["name"]!.GetValue<string>() == "groups")["config"]!["user.attribute"]!.GetValue<string>());
    }

    [Fact]
    public async Task Existing_idp_is_updated_in_place_and_can_be_disabled()
    {
        var (admin, kc) = Create();
        kc.KnownIdps.Add("oidc-2");
        var idp = new IdpConnection { Id = Guid.NewGuid(), Kind = "oidc", DisplayName = "Okta", KeycloakAlias = "oidc-2", Status = "active" };
        await admin.UpsertIdentityProviderAsync(idp, new SaveIdpRequest("oidc", "Okta", null, null, null, null, null, false, null), default);
        Assert.Contains(kc.Requests, r => r.Method == "PUT" && r.Path.EndsWith("/instances/oidc-2", StringComparison.Ordinal));
        Assert.DoesNotContain(kc.Requests, r => r.Method == "POST" && r.Path.EndsWith("/instances", StringComparison.Ordinal));

        await admin.SetIdentityProviderEnabledAsync("oidc-2", false, default);
        Assert.False(kc.Requests.Last(r => r.Method == "PUT").Body!["enabled"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Invite_creates_the_tenant_account_and_emails_the_setup_steps()
    {
        var (admin, kc) = Create("http://{tenant}.localhost:5173/login");
        await admin.InviteAsync(new InviteIdentity("new@x.example", "Ahmed", "Al-Salem", "ar", RequireTotp: true), default);

        var created = kc.Requests.Single(r => r.Method == "POST" && r.Path == "/admin/realms/epms/users").Body!;
        Assert.Equal("new@x.example", created["username"]!.GetValue<string>());
        Assert.False(created["emailVerified"]!.GetValue<bool>());
        Assert.Equal("nour", created["attributes"]!["organization"]![0]!.GetValue<string>());
        Assert.Equal("ar", created["attributes"]!["locale"]![0]!.GetValue<string>());
        Assert.Null(created["credentials"]); // no password is ever set by the admin
        string[] steps = ["UPDATE_PASSWORD", "VERIFY_EMAIL", "CONFIGURE_TOTP"];
        Assert.Equal(steps, created["requiredActions"]!.AsArray().Select(a => a!.GetValue<string>()));

        var email = kc.Requests.Single(r => r.Path == "/admin/realms/epms/users/new1/execute-actions-email");
        Assert.Equal("PUT", email.Method);
        Assert.Equal(steps, email.Body!.AsArray().Select(a => a!.GetValue<string>()));
        var url = kc.Urls.Single(u => u.Contains("/execute-actions-email", StringComparison.Ordinal));
        Assert.Contains("lifespan=604800", url);
        Assert.Contains("client_id=epms-bff", url);
        Assert.Contains($"redirect_uri={Uri.EscapeDataString("http://nour.localhost:5173/login")}", url);
    }

    [Fact]
    public async Task Invite_without_totp_policy_asks_only_for_password_and_email()
    {
        var (admin, kc) = Create();
        await admin.InviteAsync(new InviteIdentity("new@x.example", "Lina", "", "en", RequireTotp: false), default);
        var email = kc.Requests.Single(r => r.Path.EndsWith("/execute-actions-email", StringComparison.Ordinal));
        string[] steps = ["UPDATE_PASSWORD", "VERIFY_EMAIL"];
        Assert.Equal(steps, email.Body!.AsArray().Select(a => a!.GetValue<string>()));
        Assert.DoesNotContain(kc.Urls, u => u.Contains("redirect_uri", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Invite_of_an_existing_account_adds_the_tenant_and_never_resets_its_password()
    {
        var (admin, kc) = Create();
        await admin.InviteAsync(new InviteIdentity("local@x.example", "Omar", "Saleh", "en", RequireTotp: false), default);

        Assert.DoesNotContain(kc.Requests, r => r.Method == "POST" && r.Path == "/admin/realms/epms/users");
        var update = kc.Requests.Single(r => r.Method == "PUT" && r.Path == "/admin/realms/epms/users/u1").Body!;
        Assert.Equal("nour", update["attributes"]!["organization"]![0]!.GetValue<string>());
        Assert.Null(update["credentials"]);
        Assert.DoesNotContain(kc.Requests, r => r.Path.EndsWith("/execute-actions-email", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Invite_into_a_tenant_that_requires_mfa_makes_an_existing_account_without_otp_enrol()
    {
        var (admin, kc) = Create();
        await admin.InviteAsync(new InviteIdentity("local@x.example", "Omar", "Saleh", "en", RequireTotp: true), default);
        var update = kc.Requests.Single(r => r.Method == "PUT" && r.Path == "/admin/realms/epms/users/u1").Body!;
        Assert.Contains("CONFIGURE_TOTP", update["requiredActions"]!.AsArray().Select(a => a!.GetValue<string>()));
        var email = kc.Requests.Single(r => r.Path.EndsWith("/users/u1/execute-actions-email", StringComparison.Ordinal));
        string[] steps = ["CONFIGURE_TOTP"];
        Assert.Equal(steps, email.Body!.AsArray().Select(a => a!.GetValue<string>()));

        // An account that already has OTP keeps it and gets no new step.
        var (admin2, kc2) = Create();
        await admin2.InviteAsync(new InviteIdentity("otp@x.example", "Lina", "Haddad", "en", RequireTotp: true), default);
        Assert.DoesNotContain(kc2.Requests, r => r.Path.EndsWith("/execute-actions-email", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Reset_mfa_removes_otp_requires_enrolment_and_ends_sessions()
    {
        var (admin, kc) = Create();
        Assert.Equal(MfaResetResult.Reset, await admin.ResetMfaAsync("otp@x.example", default));

        Assert.Contains(kc.Requests, r => r.Method == "DELETE" && r.Path == "/admin/realms/epms/users/u2/credentials/c2");
        Assert.DoesNotContain(kc.Requests, r => r.Method == "DELETE" && r.Path.EndsWith("/credentials/c1", StringComparison.Ordinal)); // password kept
        var update = kc.Requests.Single(r => r.Method == "PUT" && r.Path == "/admin/realms/epms/users/u2").Body!;
        Assert.Contains("CONFIGURE_TOTP", update["requiredActions"]!.AsArray().Select(a => a!.GetValue<string>()));
        Assert.Contains(kc.Requests, r => r.Method == "POST" && r.Path == "/admin/realms/epms/users/u2/logout");

        var (other, kc2) = Create();
        Assert.Equal(MfaResetResult.NoAccount, await other.ResetMfaAsync("nobody@x.example", default));
        Assert.DoesNotContain(kc2.Requests, r => r.Method is "DELETE" or "PUT");
    }

    [Theory]
    [InlineData("shared@x.example")] // also used by another organization
    [InlineData("other@x.example")]  // belongs to another organization only
    public async Task Reset_mfa_never_touches_an_account_another_tenant_uses(string email)
    {
        var (admin, kc) = Create();
        Assert.Equal(MfaResetResult.SharedAccount, await admin.ResetMfaAsync(email, default));
        Assert.DoesNotContain(kc.Requests, r => r.Method is "DELETE" or "PUT" || r.Path.EndsWith("/logout", StringComparison.Ordinal));
    }
}
