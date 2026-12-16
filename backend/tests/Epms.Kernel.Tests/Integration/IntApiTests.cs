using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Modules.Exc.Contracts;
using Epms.Modules.Int.Application;
using Epms.Modules.Int.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace Epms.Kernel.Tests.Integration;

/// <summary>
/// M20 public API, webhooks and SCIM on the real host: API clients (secret once, last 4, scopes, rotate, revoke, cross-tenant), the scope guard,
/// signed webhook delivery with retries, dead and replay, the SSRF guard on subscriptions, SCIM create/filter/patch/deactivate with tenant isolation,
/// and that no secret ever reaches the logs.
/// </summary>
[Collection("epms")]
public sealed class IntApiTests(EpmsFixture f)
{
    private const string Admin = "u09", Sara = "u01";

    private HttpClient C(string user, string tenant = "nour") => f.Client(tenant: tenant, user: user);

    /// <summary>The tenant admin who also holds what the test clients carry (an admin can only give a client access they hold themselves).</summary>
    private HttpClient GrantingAdmin()
    {
        var c = C(Admin);
        c.DefaultRequestHeaders.Add("X-Dev-Permissions", "doc.view_published,doc.edit,cmp.manage_mapping,exc.view,exc.request");
        return c;
    }

    private HttpClient WithOnly(string user, string permissions)
    {
        var c = f.Client(user: user, roles: "employee");
        c.DefaultRequestHeaders.Add("X-Dev-Permissions", permissions);
        return c;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private static async Task<JsonElement> Problem(HttpResponseMessage r, HttpStatusCode status)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == status, $"expected {(int)status}, got {(int)r.StatusCode} {text}");
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement;
    }

    private HttpClient Bearer(string token, string tenant = "nour")
    {
        var c = f.Client(tenant: tenant, user: null);
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    private async Task<(string ClientId, string Secret, Guid Id)> NewClientAsync(string name, params string[] scopes)
    {
        var r = await Json(await GrantingAdmin().PostAsJsonAsync("/api/v1/int/api-clients", new { name, scopes }));
        return (r.GetProperty("client").GetProperty("clientId").GetString()!, r.GetProperty("secret").GetString()!, r.GetProperty("client").GetProperty("id").GetGuid());
    }

    private async Task<HttpResponseMessage> TokenAsync(string clientId, string secret, string? scope = null, string tenant = "nour")
    {
        var form = new Dictionary<string, string> { ["grant_type"] = "client_credentials", ["client_id"] = clientId, ["client_secret"] = secret };
        if (scope is not null) form["scope"] = scope;
        return await f.Client(tenant: tenant, user: null).PostAsync("/api/v1/oauth/token", new FormUrlEncodedContent(form));
    }

    private async Task<string> AccessTokenAsync(string clientId, string secret) =>
        (await Json(await TokenAsync(clientId, secret))).GetProperty("access_token").GetString()!;

    [Fact]
    public async Task Api_client_secret_is_shown_once_and_scopes_are_enforced()
    {
        var (clientId, secret, id) = await NewClientAsync($"GRC sync {Guid.NewGuid():N}"[..20], "documents.read", "mappings.read");
        Assert.StartsWith("epcs_", secret);

        var list = await Json(await C(Admin).GetAsync("/api/v1/int/api-clients"));
        var row = list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == id);
        Assert.Equal(secret[^4..], row.GetProperty("secretLast4").GetString());
        Assert.DoesNotContain(secret, list.GetRawText());

        var token = await Json(await TokenAsync(clientId, secret));
        Assert.Equal("Bearer", token.GetProperty("token_type").GetString());
        Assert.Equal("documents.read mappings.read", token.GetProperty("scope").GetString());
        var api = Bearer(token.GetProperty("access_token").GetString()!);

        var docs = await Json(await api.GetAsync("/api/v1/lib/documents?limit=5"));
        Assert.True(docs.GetProperty("items").GetArrayLength() > 0);

        var post = await api.PostAsJsonAsync("/api/v1/lib/documents", new { typeCode = "POL", titleEn = "x" });
        Assert.Equal("insufficient_scope", (await Problem(post, HttpStatusCode.Forbidden)).GetProperty("code").GetString());
        Assert.Contains("insufficient_scope", post.Headers.WwwAuthenticate.ToString());

        // Screens-only endpoints are not part of the public API.
        Assert.Equal("endpoint_not_public", (await Problem(await api.GetAsync("/api/v1/int/connectors"), HttpStatusCode.Forbidden)).GetProperty("code").GetString());

        // A token is bound to its tenant: on another tenant's host it is refused before anything is read.
        await Problem(await Bearer(token.GetProperty("access_token").GetString()!, "test-b").GetAsync("/api/v1/lib/documents"), HttpStatusCode.Forbidden);

        // Requesting a scope the client doesn't hold, a wrong secret and an unknown grant.
        Assert.Equal("invalid_scope", (await Json400(await TokenAsync(clientId, secret, "documents.write"))));
        Assert.Equal(HttpStatusCode.Unauthorized, (await TokenAsync(clientId, secret + "x")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await TokenAsync(clientId, secret, tenant: "test-b")).StatusCode);
    }

    private static async Task<string> Json400(HttpResponseMessage r)
    {
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetString()!;
    }

    [Fact]
    public async Task Rotate_and_revoke_end_existing_tokens_at_once()
    {
        var (clientId, secret, id) = await NewClientAsync($"Rotate {Guid.NewGuid():N}"[..20], "documents.read");
        var oldToken = await AccessTokenAsync(clientId, secret);
        Assert.Equal(HttpStatusCode.OK, (await Bearer(oldToken).GetAsync("/api/v1/lib/documents?limit=1")).StatusCode);

        var rotated = await Json(await GrantingAdmin().PostAsync($"/api/v1/int/api-clients/{id}/rotate", null));
        var newSecret = rotated.GetProperty("secret").GetString()!;
        Assert.NotEqual(secret, newSecret);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Bearer(oldToken).GetAsync("/api/v1/lib/documents?limit=1")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await TokenAsync(clientId, secret)).StatusCode);
        var newToken = await AccessTokenAsync(clientId, newSecret);
        Assert.Equal(HttpStatusCode.OK, (await Bearer(newToken).GetAsync("/api/v1/lib/documents?limit=1")).StatusCode);

        await Json(await C(Admin).PostAsync($"/api/v1/int/api-clients/{id}/revoke", null));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Bearer(newToken).GetAsync("/api/v1/lib/documents?limit=1")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await TokenAsync(clientId, newSecret)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Bearer("epat_not-a-token").GetAsync("/api/v1/lib/documents")).StatusCode);

        var audit = await f.ScalarAsync($"SELECT count(*) FROM kernel.audit_event WHERE object_id = '{id}' AND action LIKE 'int.api_client.%'", f.Nour.Id);
        Assert.Equal(3, audit);
    }

    [Fact]
    public async Task Management_needs_the_integration_permission()
    {
        await Problem(await C(Sara).GetAsync("/api/v1/int/api-clients"), HttpStatusCode.Forbidden);
        await Problem(await C(Sara).PostAsJsonAsync("/api/v1/int/webhooks", new { url = "https://receiver.test/x", events = new[] { "*" } }), HttpStatusCode.Forbidden);
        await Problem(await C(Sara).GetAsync("/api/v1/int/scim-tokens"), HttpStatusCode.Forbidden);
        // config.org alone no longer manages integrations; SCIM tokens also need a user-provisioning key.
        await Problem(await WithOnly(Sara, "config.org").GetAsync("/api/v1/int/api-clients"), HttpStatusCode.Forbidden);
        await Problem(await WithOnly(Sara, "integrations.manage").PostAsJsonAsync("/api/v1/int/scim-tokens", new { name = "x" }), HttpStatusCode.Forbidden);
        // No privilege escalation through a client: the plain tenant admin doesn't read documents, so can't create a documents.read client.
        var esc = await Problem(await C(Admin).PostAsJsonAsync("/api/v1/int/api-clients", new { name = "Escalate", scopes = new[] { "documents.read" } }), HttpStatusCode.Forbidden);
        Assert.Equal("scope_not_grantable", esc.GetProperty("code").GetString());
        // A custom outbound proxy is on-prem only.
        var proxy = await Problem(await C(Admin).PutAsJsonAsync("/api/v1/int/proxy", new { proxyUrl = "http://proxy.corp.example:3128", allowList = Array.Empty<string>() }), HttpStatusCode.BadRequest);
        Assert.Equal("proxy_not_allowed", proxy.GetProperty("errors").GetProperty("proxyUrl")[0].GetString());
        var bad = await Problem(await C(Admin).PostAsJsonAsync("/api/v1/int/api-clients", new { name = "x", scopes = new[] { "root.all" } }), HttpStatusCode.BadRequest);
        Assert.True(bad.GetProperty("errors").TryGetProperty("scopes", out _));
    }

    [Theory]
    [InlineData("https://10.0.0.5/hook", "url_not_allowed")]
    [InlineData("https://169.254.169.254/latest", "url_not_allowed")]
    [InlineData("https://localhost/hook", "url_not_allowed")]
    [InlineData("http://receiver.test/hook", "url_not_https")]
    [InlineData("https://internal.receiver.test/hook", "url_not_allowed")]
    public async Task Webhook_urls_are_ssrf_guarded(string url, string code)
    {
        f.Outbound.Dns["internal.receiver.test"] = [IPAddress.Parse("10.1.2.3")];
        var p = await Problem(await C(Admin).PostAsJsonAsync("/api/v1/int/webhooks", new { url, events = new[] { "exception.*" } }), HttpStatusCode.BadRequest);
        Assert.Equal(code, p.GetProperty("errors").GetProperty("url")[0].GetString());
    }

    private async Task PublishAsync(Func<IServiceProvider, Task> work)
    {
        await using (var scope = await f.TenantScope(f.Nour))
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(_ => work(scope.ServiceProvider));
        await f.DrainJobsAsync();
    }

    private async Task SweepAsync()
    {
        await using (var scope = await f.TenantScope(f.Nour))
            await ActivatorUtilities.CreateInstance<WebhookSweepJob>(scope.ServiceProvider).RunAsync(new TenantJobContext(f.Nour.Id, Guid.NewGuid().ToString(), null), default);
        await f.DrainJobsAsync();
    }

    [Fact]
    public async Task Webhook_is_signed_retried_with_backoff_dead_after_24h_and_replayed_with_the_same_event_id()
    {
        var host = $"r{Guid.NewGuid():N}.receiver.test";
        var status = HttpStatusCode.OK;
        f.Outbound.Responders[host] = _ => new HttpResponseMessage(status);
        var created = await Json(await C(Admin).PostAsJsonAsync("/api/v1/int/webhooks", new { url = $"https://{host}/epms", events = new[] { "exception.*" } }));
        var secret = created.GetProperty("secret").GetString()!;
        var subId = created.GetProperty("webhook").GetProperty("id").GetGuid();

        // 1. Delivered and signed.
        var evt = new ExceptionApproved(Guid.NewGuid(), "EXC-9001", Guid.NewGuid(), new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 30), "low");
        await PublishAsync(sp => sp.GetRequiredService<WebhookEventHandlers>().HandleAsync(evt, default));
        var first = Assert.Single(f.Outbound.To(host));
        Assert.True(WebhookSignature.Verify(secret, first.Headers["EPMS-Signature"], first.Body, DateTimeOffset.UtcNow));
        Assert.Equal(evt.EventId.ToString(), first.Headers["EPMS-Event-Id"]);
        Assert.Equal("1", first.Headers["EPMS-Delivery-Attempt"]);
        using (var body = JsonDocument.Parse(first.Body))
        {
            Assert.Equal("exception.approved", body.RootElement.GetProperty("type").GetString());
            Assert.Equal("nour", body.RootElement.GetProperty("tenant").GetString());
            Assert.Equal("EXC-9001", body.RootElement.GetProperty("data").GetProperty("code").GetString());
        }
        // A redelivered event adds nothing (SDC-07); an event outside the subscription isn't sent.
        await PublishAsync(sp => sp.GetRequiredService<WebhookEventHandlers>().HandleAsync(evt, default));
        Assert.Single(f.Outbound.To(host));

        // 2. Receiver down: failed with a retry time; recovers after 2 hours; delivered on retry.
        status = HttpStatusCode.InternalServerError;
        var e2 = new ExceptionExpired(Guid.NewGuid(), "EXC-9002", Guid.NewGuid(), new DateOnly(2026, 2, 1));
        await PublishAsync(sp => sp.GetRequiredService<WebhookEventHandlers>().HandleAsync(e2, default));
        var deliveries = await Json(await C(Admin).GetAsync($"/api/v1/int/webhooks/{subId}/deliveries"));
        var d2 = deliveries.GetProperty("items").EnumerateArray().First(d => d.GetProperty("eventId").GetGuid() == e2.EventId);
        Assert.Equal("failed", d2.GetProperty("status").GetString());
        Assert.Equal(500, d2.GetProperty("httpStatus").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, d2.GetProperty("nextAttemptAt").ValueKind);
        try
        {
            for (var minutes = 1; minutes <= 120; minutes *= 2)
            {
                f.Clock.Offset += TimeSpan.FromMinutes(minutes);
                await SweepAsync();
            }
            status = HttpStatusCode.NoContent;
            // The receiver is back after ~2 h; the next retry (after 128 min) delivers.
            f.Clock.Offset += TimeSpan.FromHours(3);
            await SweepAsync();
        }
        finally { f.Clock.Offset = TimeSpan.Zero; }
        var attempts = f.Outbound.To(host).Where(r => r.Headers["EPMS-Event-Id"] == e2.EventId.ToString()).ToList();
        Assert.True(attempts.Count >= 3, $"{attempts.Count} attempts");
        Assert.Equal(attempts.Count.ToString(), attempts[^1].Headers["EPMS-Delivery-Attempt"]);
        Assert.Equal("delivered", await DeliveryStatusAsync(subId, e2.EventId));

        // 3. Down for good: dead after the 24-hour window; Replay failed re-sends it with a new attempt and the same event id.
        status = HttpStatusCode.BadGateway;
        var e3 = new ExceptionExpiring(Guid.NewGuid(), "EXC-9003", Guid.NewGuid(), new DateOnly(2026, 3, 1), 30);
        await PublishAsync(sp => sp.GetRequiredService<WebhookEventHandlers>().HandleAsync(e3, default));
        try
        {
            for (var h = 0; h < 26; h++)
            {
                f.Clock.Offset += TimeSpan.FromHours(1);
                await SweepAsync();
            }
        }
        finally { f.Clock.Offset = TimeSpan.Zero; }
        Assert.Equal("dead", await DeliveryStatusAsync(subId, e3.EventId));
        status = HttpStatusCode.OK;
        var since = DateTimeOffset.UtcNow.AddHours(-1).ToString("O");
        var replay = await Json(await C(Admin).PostAsync($"/api/v1/int/webhooks/{subId}/replay?status=failed&since={Uri.EscapeDataString(since)}", null));
        Assert.True(replay.GetProperty("requeued").GetInt32() >= 1);
        await f.DrainJobsAsync();
        Assert.Equal("delivered", await DeliveryStatusAsync(subId, e3.EventId));
        var last = f.Outbound.To(host).Last(r => r.Headers["EPMS-Event-Id"] == e3.EventId.ToString());
        Assert.True(int.Parse(last.Headers["EPMS-Delivery-Attempt"]) > 1);

        // The chart and the list reflect it.
        var stats = await Json(await C(Admin).GetAsync("/api/v1/int/webhooks/stats?days=14"));
        Assert.Equal(14, stats.GetProperty("days").GetArrayLength());
        Assert.True(stats.GetProperty("days").EnumerateArray().Sum(d => d.GetProperty("failed").GetInt32()) > 0);
        var hooks = await Json(await C(Admin).GetAsync("/api/v1/int/webhooks"));
        Assert.Equal(14, hooks.GetProperty("catalogue").GetArrayLength());
        Assert.DoesNotContain(secret, hooks.GetRawText());
    }

    private async Task<string> DeliveryStatusAsync(Guid sub, Guid eventId)
    {
        var list = await Json(await C(Admin).GetAsync($"/api/v1/int/webhooks/{sub}/deliveries?limit=200"));
        return list.GetProperty("items").EnumerateArray().First(d => d.GetProperty("eventId").GetGuid() == eventId).GetProperty("status").GetString()!;
    }

    // ── SCIM ────────────────────────────────────────────────────────────────────────────────────────────────────

    private HttpClient ScimClient(string token, string tenant = "nour")
    {
        var c = f.Client(tenant: tenant, user: null);
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    private static StringContent ScimBody(object o) => new(JsonSerializer.Serialize(o), Encoding.UTF8, "application/scim+json");

    [Fact]
    public async Task Scim_provisions_filters_patches_and_deprovisions_with_tenant_isolation()
    {
        var created = await Json(await C(Admin).PostAsJsonAsync("/api/v1/int/scim-tokens", new { name = "Entra ID", expiresInDays = 365 }));
        var token = created.GetProperty("secret").GetString()!;
        var tokenId = created.GetProperty("token").GetProperty("id").GetGuid();
        var scim = ScimClient(token);

        var cfg = await Json(await scim.GetAsync("/scim/v2/ServiceProviderConfig"));
        Assert.True(cfg.GetProperty("patch").GetProperty("supported").GetBoolean());

        var email = $"scim.{Guid.NewGuid():N}"[..17] + "@nour.example";
        var post = await scim.PostAsync("/scim/v2/Users", ScimBody(new
        {
            schemas = new[] { "urn:ietf:params:scim:schemas:core:2.0:User" }, userName = email, externalId = "ext-1", active = true,
            name = new { givenName = "Scim", familyName = "Person" }, emails = new[] { new { value = email, primary = true } },
        }));
        Assert.Equal(HttpStatusCode.Created, post.StatusCode);
        Assert.Equal("application/scim+json", post.Content.Headers.ContentType!.MediaType);
        var user = await Json(post);
        var id = user.GetProperty("id").GetString()!;
        Assert.True(user.GetProperty("active").GetBoolean());

        Assert.Equal(HttpStatusCode.Conflict, (await scim.PostAsync("/scim/v2/Users", ScimBody(new { userName = email }))).StatusCode);

        var found = await Json(await scim.GetAsync($"/scim/v2/Users?filter={Uri.EscapeDataString($"userName eq \"{email.ToUpperInvariant()}\"")}"));
        Assert.Equal(1, found.GetProperty("totalResults").GetInt32());
        Assert.Equal(id, found.GetProperty("Resources")[0].GetProperty("id").GetString());
        var none = await Json(await scim.GetAsync($"/scim/v2/Users?filter={Uri.EscapeDataString("userName eq \"nobody@nour.example\"")}"));
        Assert.Equal(0, none.GetProperty("totalResults").GetInt32());

        // Group with the user as member.
        var group = await Json(await scim.PostAsync("/scim/v2/Groups", ScimBody(new { displayName = $"SCIM group {Guid.NewGuid():N}"[..20], members = new[] { new { value = id } } })));
        Assert.Equal(1, group.GetProperty("members").GetArrayLength());

        // Entra ID deprovisions with PATCH active=False (a string): sessions revoked, Iam.UserDeactivated published.
        var patch = await scim.PatchAsync($"/scim/v2/Users/{id}", ScimBody(new
        {
            schemas = new[] { "urn:ietf:params:scim:api:messages:2.0:PatchOp" }, Operations = new[] { new { op = "Replace", path = "active", value = "False" } },
        }));
        Assert.False((await Json(patch)).GetProperty("active").GetBoolean());
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM iam.\"user\" WHERE id = '{id}' AND status = 'deactivated'", f.Nour.Id));
        Assert.True(await f.ScalarAsync($"SELECT count(*) FROM kernel.outbox_message WHERE type = 'Iam.UserDeactivated' AND payload->>'userId' = '{id}'", f.Nour.Id) >= 1);

        // Tenant isolation, revocation, garbage tokens.
        Assert.Equal(HttpStatusCode.Unauthorized, (await ScimClient(token, "test-b").GetAsync("/scim/v2/Users")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ScimClient("epscim_wrong").GetAsync("/scim/v2/Users")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.Client(user: null).GetAsync("/scim/v2/Users")).StatusCode);
        await Json(await C(Admin).PostAsync($"/api/v1/int/scim-tokens/{tokenId}/revoke", null));
        Assert.Equal(HttpStatusCode.Unauthorized, (await scim.GetAsync("/scim/v2/Users")).StatusCode);

        var list = await Json(await C(Admin).GetAsync("/api/v1/int/scim-tokens"));
        Assert.False(list.GetProperty("items").EnumerateArray().First().GetProperty("allowAdoption").GetBoolean());
        Assert.EndsWith("/scim/v2", list.GetProperty("baseUrl").GetString());
        Assert.DoesNotContain(token, list.GetRawText());
    }

    [Fact]
    public async Task Scim_never_takes_over_existing_people_or_groups()
    {
        var token = (await Json(await C(Admin).PostAsJsonAsync("/api/v1/int/scim-tokens", new { name = "No adoption" }))).GetProperty("secret").GetString()!;
        var scim = ScimClient(token);
        var sara = (await Json(await C(Sara).GetAsync("/api/v1/me"))).GetProperty("user").GetProperty("email").GetString()!;
        var admin = (await Json(await C(Admin).GetAsync("/api/v1/me"))).GetProperty("user").GetProperty("email").GetString()!;

        // A read never links anyone.
        var found = await Json(await scim.GetAsync($"/scim/v2/Users?filter={Uri.EscapeDataString($"userName eq \"{sara}\"")}"));
        Assert.Equal(0, found.GetProperty("totalResults").GetInt32());
        Assert.Equal(0, await f.ScalarAsync($"SELECT count(*) FROM int.scim_user WHERE lower(user_name) = lower('{sara}')", f.Nour.Id));
        // Creating an existing person without the admin's opt-in is a conflict.
        Assert.Equal(HttpStatusCode.Conflict, (await scim.PostAsync("/scim/v2/Users", ScimBody(new { userName = sara }))).StatusCode);
        // Even with the opt-in, an administrator account is never taken over.
        var adopting = ScimClient((await Json(await C(Admin).PostAsJsonAsync("/api/v1/int/scim-tokens", new { name = "Adoption", allowAdoption = true }))).GetProperty("secret").GetString()!);
        Assert.Equal(HttpStatusCode.Conflict, (await adopting.PostAsync("/scim/v2/Users", ScimBody(new { userName = admin }))).StatusCode);

        // A group name already used by an EPMS group SCIM didn't create: 409, and that group's members are untouched.
        const string name = "Finance approvers"; // a seeded M02 group (D-M03-1)
        Assert.Equal(1, await f.ScalarAsync($"SELECT count(*) FROM adm.\"group\" WHERE name_en = '{name}'", f.Nour.Id));
        var before = await f.ScalarAsync("SELECT count(*) FROM adm.group_member", f.Nour.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await scim.PostAsync("/scim/v2/Groups", ScimBody(new { displayName = name, members = Array.Empty<object>() }))).StatusCode);
        Assert.Equal(before, await f.ScalarAsync("SELECT count(*) FROM adm.group_member", f.Nour.Id));
    }

    [Fact]
    public async Task Delegated_authorization_needs_explicit_consent_bound_to_the_user()
    {
        const string redirect = "https://grc.receiver.test/callback";
        var created = await Json(await GrantingAdmin().PostAsJsonAsync("/api/v1/int/api-clients",
            new { name = $"Delegated {Guid.NewGuid():N}"[..20], scopes = new[] { "documents.read", "exceptions.read" }, redirectUris = new[] { redirect } }));
        var clientId = created.GetProperty("client").GetProperty("clientId").GetString()!;
        var secret = created.GetProperty("secret").GetString()!;
        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk", challenge = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";
        string Url(string scope, string? redir = null, string method = "S256") =>
            $"/oauth/authorize?response_type=code&client_id={clientId}&redirect_uri={Uri.EscapeDataString(redir ?? redirect)}&scope={Uri.EscapeDataString(scope)}&state=xyz&code_challenge={challenge}&code_challenge_method={method}";
        var sara = C(Sara);

        // Unregistered redirect: shown as an error, never redirected. Plain PKCE and a scope Sara doesn't hold (exc.view): error redirects.
        Assert.Equal(HttpStatusCode.BadRequest, (await sara.GetAsync(Url("documents.read", "https://evil.example/cb"))).StatusCode);
        Assert.Contains("error=invalid_request", (await sara.GetAsync(Url("documents.read", method: "plain"))).Headers.Location!.ToString());
        Assert.Contains("error=invalid_scope", (await sara.GetAsync(Url("exceptions.read"))).Headers.Location!.ToString());

        // GET shows the consent page and issues nothing.
        var page = await sara.GetAsync(Url("documents.read"));
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("grc.receiver.test", html);
        Assert.Contains("documents.read", html);
        var consent = System.Text.RegularExpressions.Regex.Match(html, "name=\"consent\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(consent);

        // The consent token is bound to the person who saw the page.
        var stolen = await C(Admin).PostAsync("/oauth/authorize", new FormUrlEncodedContent(new Dictionary<string, string> { ["consent"] = consent, ["decision"] = "approve" }));
        Assert.Equal(HttpStatusCode.BadRequest, stolen.StatusCode);
        // It was consumed by that attempt (single use): Sara starts again.
        html = await (await sara.GetAsync(Url("documents.read"))).Content.ReadAsStringAsync();
        consent = System.Text.RegularExpressions.Regex.Match(html, "name=\"consent\" value=\"([^\"]+)\"").Groups[1].Value;
        var approved = await sara.PostAsync("/oauth/authorize", new FormUrlEncodedContent(new Dictionary<string, string> { ["consent"] = consent, ["decision"] = "approve" }));
        var location = approved.Headers.Location!.ToString();
        Assert.StartsWith(redirect + "?code=", location);
        Assert.Equal(HttpStatusCode.BadRequest, (await sara.PostAsync("/oauth/authorize",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["consent"] = consent, ["decision"] = "approve" }))).StatusCode);
        var code = Uri.UnescapeDataString(System.Text.RegularExpressions.Regex.Match(location, "code=([^&]+)").Groups[1].Value);

        var token = await Json(await f.Client(user: null).PostAsync("/api/v1/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = clientId, ["client_secret"] = secret, ["code"] = code, ["redirect_uri"] = redirect, ["code_verifier"] = verifier,
        })));
        Assert.Equal(HttpStatusCode.OK, (await Bearer(token.GetProperty("access_token").GetString()!).GetAsync("/api/v1/lib/documents?limit=1")).StatusCode);
        Assert.True(await f.ScalarAsync("SELECT count(*) FROM kernel.audit_event WHERE action = 'int.api_client.authorized'", f.Nour.Id) >= 1);
    }

    [Fact]
    public async Task Post_tag_review_feeds_never_take_over_groups_or_widen_scope()
    {
        // Directory rule naming an EPMS group the connector didn't create: refused at save.
        var dirAdmin = C(Admin);
        var dir = await dirAdmin.PostAsJsonAsync("/api/v1/int/directories", new
        {
            kind = "okta", name = "Okta", config = new { orgUrl = "https://nour.okta.test", groupId = "00g1" }, secrets = new { apiToken = "okta-token-123" },
            rules = new { groupRoles = Array.Empty<object>(), groupGroups = new[] { new { group = "finance", groupName = "Finance approvers" } }, deactivateOnRemoval = false },
        });
        Assert.Equal("group_not_owned", (await Problem(dir, (HttpStatusCode)422)).GetProperty("code").GetString());

        // BI feed run-as: the plain Tenant Admin can't point the feed at an account with a reporting scope they don't hold; themselves is fine.
        var reem = (await Json(await C("u05").GetAsync("/api/v1/me"))).GetProperty("user").GetProperty("id").GetString();
        var me = (await Json(await C(Admin).GetAsync("/api/v1/me"))).GetProperty("user").GetProperty("id").GetString();
        object Bi(string? runAs) => new
        {
            config = new { target = "sftp", host = "sftp.bi.test", port = 22, path = "/bi", username = "epms", datasets = new[] { "documents" }, hour = 6, runAsUserId = runAs },
            secrets = new { password = "bi-sftp-pw-123" },
        };
        Assert.Equal("run_as_not_grantable", (await Problem(await C(Admin).PutAsJsonAsync("/api/v1/int/connectors/bi_feed", Bi(reem)), (HttpStatusCode)422)).GetProperty("code").GetString());
        var saved = await Json(await C(Admin).PutAsJsonAsync("/api/v1/int/connectors/bi_feed", Bi(me)));
        Assert.Equal(me, saved.GetProperty("config").GetProperty("runAsSetBy").GetString());

        // Non-HTTP targets (SFTP, syslog): one vetted resolution; bad names and private answers are refused.
        f.Outbound.Dns["sftp.private.test"] = [IPAddress.Parse("10.2.3.4")];
        await using var scope = await f.TenantScope(f.Nour);
        var outbound = scope.ServiceProvider.GetRequiredService<IOutboundHttp>();
        Assert.Equal("host_invalid", (await Assert.ThrowsAsync<OutboundBlockedException>(() => outbound.ResolveVettedAsync("bad host;rm", default))).Code);
        Assert.Equal("url_not_allowed", (await Assert.ThrowsAsync<OutboundBlockedException>(() => outbound.ResolveVettedAsync("sftp.private.test", default))).Code);
        Assert.Equal("url_not_allowed", (await Assert.ThrowsAsync<OutboundBlockedException>(() => outbound.ResolveVettedAsync("169.254.169.254", default))).Code);
        Assert.Equal(IPAddress.Parse("93.184.216.34"), await outbound.ResolveVettedAsync("sftp.ok.test", default));
    }

    [Fact]
    public async Task Secrets_never_reach_the_logs()
    {
        var (clientId, secret, _) = await NewClientAsync($"Logs {Guid.NewGuid():N}"[..20], "documents.read");
        var access = await AccessTokenAsync(clientId, secret);
        await Bearer(access).GetAsync("/api/v1/lib/documents?limit=1");
        await TokenAsync(clientId, secret + "wrong");
        var scim = (await Json(await C(Admin).PostAsJsonAsync("/api/v1/int/scim-tokens", new { name = "logs" }))).GetProperty("secret").GetString()!;
        await ScimClient(scim).GetAsync("/scim/v2/Users?count=1");
        var hook = (await Json(await C(Admin).PostAsJsonAsync("/api/v1/int/webhooks",
            new { url = $"https://l{Guid.NewGuid():N}.receiver.test/x", events = new[] { "user.*" } }))).GetProperty("secret").GetString()!;
        foreach (var s in new[] { secret, access, scim, hook })
            Assert.DoesNotContain(f.Logs.Events, e => e.Json.Contains(s, StringComparison.Ordinal));
        // And never in clear in the database.
        Assert.Equal(0, await f.ScalarAsync($"SELECT count(*) FROM int.api_client WHERE secret_last4 = '{secret}'", f.Nour.Id));
        Assert.Equal(0, await f.ScalarAsync($"SELECT count(*) FROM int.webhook_subscription WHERE position(convert_to('{hook}', 'UTF8') in secret_enc) > 0", f.Nour.Id));
    }
}
