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
        public HashSet<string> KnownIdps { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var path = req.RequestUri!.AbsolutePath;
            var text = req.Content is null ? null : await req.Content.ReadAsStringAsync(ct);
            JsonNode? body = null;
            if (!string.IsNullOrEmpty(text) && text.TrimStart().StartsWith('{')) body = JsonNode.Parse(text);
            Requests.Add((req.Method.Method, path, body));
            string? json = path switch
            {
                _ when path.EndsWith("/openid-connect/token", StringComparison.Ordinal) => """{"access_token":"t"}""",
                _ when path.EndsWith("/required-actions/CONFIGURE_TOTP", StringComparison.Ordinal) && req.Method == HttpMethod.Get =>
                    """{"alias":"CONFIGURE_TOTP","enabled":true,"defaultAction":true}""",
                _ when path.EndsWith("/users", StringComparison.Ordinal) && req.RequestUri.Query.Contains("local%40x.example") =>
                    """[{"id":"u1","requiredActions":[]}]""",
                _ when path.EndsWith("/users", StringComparison.Ordinal) && req.RequestUri.Query.Contains("otp%40x.example") =>
                    """[{"id":"u2","requiredActions":[]}]""",
                _ when path.EndsWith("/users", StringComparison.Ordinal) => "[]",
                _ when path.EndsWith("/users/u1/credentials", StringComparison.Ordinal) => """[{"type":"password"}]""",
                _ when path.EndsWith("/users/u2/credentials", StringComparison.Ordinal) => """[{"type":"password"},{"type":"otp"}]""",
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

    private static (KeycloakIdentityAdmin Admin, FakeKeycloak Kc) Create()
    {
        var kc = new FakeKeycloak();
        var opts = Options.Create(new KeycloakAdminOptions { Url = "http://kc:8080", ClientSecret = "s" });
        return (new KeycloakIdentityAdmin(new Factory(kc), opts, new FixedTenant(), NullLogger<KeycloakIdentityAdmin>.Instance), kc);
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
}
