using System.Net;
using System.Text.Json.Nodes;
using Epms.Modules.Int.Application;
using Epms.Modules.Int.Domain;

namespace Epms.Modules.Int.Tests;

/// <summary>M20 core rules: webhook signing and backoff, the event catalogue, scopes, credentials, the SSRF guard and the SCIM parser.</summary>
public sealed class CoreRuleTests
{
    // ── Webhook signature (API-06) ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Signature_verifies_with_the_shown_secret_and_rejects_tampering()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_766_000_000);
        const string body = """{"id":"e1","type":"exception.approved","data":{"exceptionId":"x"}}""";
        var header = WebhookSignature.Sign("whsec_test", now.ToUnixTimeSeconds(), body);
        Assert.StartsWith("t=1766000000,v1=", header);
        Assert.True(WebhookSignature.Verify("whsec_test", header, body, now));
        Assert.False(WebhookSignature.Verify("whsec_other", header, body, now));
        Assert.False(WebhookSignature.Verify("whsec_test", header, body + " ", now));
        Assert.False(WebhookSignature.Verify("whsec_test", header.Replace("t=1766000000", "t=1766000001"), body, now));
        Assert.False(WebhookSignature.Verify("whsec_test", null, body, now));
        Assert.False(WebhookSignature.Verify("whsec_test", "v1=abc", body, now));
    }

    [Fact]
    public void Signature_outside_the_tolerance_is_a_replay()
    {
        var at = DateTimeOffset.FromUnixTimeSeconds(1_766_000_000);
        var header = WebhookSignature.Sign("s", at.ToUnixTimeSeconds(), "{}");
        Assert.True(WebhookSignature.Verify("s", header, "{}", at.AddMinutes(4)));
        Assert.False(WebhookSignature.Verify("s", header, "{}", at.AddMinutes(6)));
        Assert.False(WebhookSignature.Verify("s", header, "{}", at.AddMinutes(-6)));
    }

    [Fact]
    public void Signature_accepts_any_of_several_v1_values_during_rotation()
    {
        var now = DateTimeOffset.UtcNow;
        var good = WebhookSignature.Sign("new", now.ToUnixTimeSeconds(), "{}");
        var header = $"t={now.ToUnixTimeSeconds()},v1=deadbeef,{good.Split(',')[1]}";
        Assert.True(WebhookSignature.Verify("new", header, "{}", now));
    }

    [Fact]
    public void Backoff_is_exponential_capped_and_dead_after_24_hours()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), WebhookBackoff.DelayAfter(1));
        Assert.Equal(TimeSpan.FromMinutes(2), WebhookBackoff.DelayAfter(2));
        Assert.Equal(TimeSpan.FromMinutes(4), WebhookBackoff.DelayAfter(3));
        Assert.Equal(TimeSpan.FromHours(4), WebhookBackoff.DelayAfter(12));
        var schedule = WebhookBackoff.Schedule();
        Assert.Equal(TimeSpan.Zero, schedule[0]);
        Assert.True(schedule[^1] <= TimeSpan.FromHours(24));
        Assert.True(schedule[^1] > TimeSpan.FromHours(20), "the window is used up to the end");
        Assert.True(schedule.Zip(schedule.Skip(1)).All(p => p.Second > p.First));
        // A receiver down for 2 hours is reached again within the window (attempt at ~2 h 7 min).
        Assert.Contains(schedule, s => s > TimeSpan.FromHours(2) && s < TimeSpan.FromHours(3));

        var start = DateTimeOffset.UtcNow;
        Assert.NotNull(WebhookBackoff.Next(start, 1, start.AddMinutes(1)));
        Assert.Null(WebhookBackoff.Next(start, 20, start.AddHours(23)));
    }

    [Theory]
    [InlineData("exception.*", "exception.approved", true)]
    [InlineData("exception.*", "exception.expired", true)]
    [InlineData("exception.*", "document.published", false)]
    [InlineData("*", "violation.created", true)]
    [InlineData("workflow.*", "workflow.task.assigned", true)]
    [InlineData("workflow.task.*", "workflow.task.completed", true)]
    [InlineData("document.published", "document.published", true)]
    [InlineData("document.published", "document.retired", false)]
    [InlineData("doc*", "document.published", false)]
    public void Event_patterns_match_with_prefix_wildcards(string pattern, string type, bool expected) =>
        Assert.Equal(expected, WebhookCatalogue.Matches(pattern, type));

    [Fact]
    public void Only_catalogue_patterns_are_valid()
    {
        Assert.Equal(14, WebhookCatalogue.Events.Length);
        Assert.True(WebhookCatalogue.IsValidPattern("exception.*"));
        Assert.True(WebhookCatalogue.IsValidPattern("*"));
        Assert.True(WebhookCatalogue.IsValidPattern("user.deprovisioned"));
        Assert.False(WebhookCatalogue.IsValidPattern("nothing.*"));
        Assert.False(WebhookCatalogue.IsValidPattern("document.deleted"));
        Assert.False(WebhookCatalogue.IsValidPattern("exception."));
    }

    [Fact]
    public void Fanout_envelope_has_ids_and_a_stable_hash()
    {
        var d = WebhookFanout.NewDelivery(Guid.NewGuid(), Guid.NewGuid(), WebhookCatalogue.DocumentPublished, DateTimeOffset.UtcNow, "nour",
            new JsonObject { ["documentId"] = Guid.Empty }, DateTimeOffset.UtcNow);
        var env = JsonNode.Parse(d.Payload)!.AsObject();
        Assert.Equal(["id", "type", "occurredAt", "tenant", "data"], env.Select(kv => kv.Key));
        Assert.Equal("nour", env["tenant"]!.GetValue<string>());
        Assert.Equal(32, d.PayloadHash.Length);
        Assert.Equal(DeliveryStatus.Pending, d.Status);
    }

    // ── Scopes and credentials (API-02/03) ──────────────────────────────────────────────────────────────────────

    [Fact]
    public void Scopes_normalise_and_grant_only_their_permissions()
    {
        Assert.Equal(["documents.read", "mappings.read"], ApiScopeCatalogue.Normalise(["mappings.read", "documents.read", "documents.read"]));
        Assert.Null(ApiScopeCatalogue.Normalise(["documents.read", "admin.all"]));
        Assert.Null(ApiScopeCatalogue.Normalise([]));
        var grants = ApiScopeCatalogue.GrantsOf(["documents.read"]);
        Assert.Equal(["doc.view_published"], grants.Keys);
        Assert.DoesNotContain("doc.edit", grants.Keys);
        Assert.True(ApiScopeCatalogue.Allows(["documents.read"], ["documents.read"]));
        Assert.False(ApiScopeCatalogue.Allows(["documents.read"], ["documents.write"]));
        Assert.False(ApiScopeCatalogue.Allows(["documents.read"], []));
        // Every scope is resource.access with read or write.
        Assert.All(ApiScopeCatalogue.All, d => Assert.Contains(d.Access, new[] { "read", "write" }));
    }

    [Fact]
    public void Credentials_are_random_prefixed_and_compared_by_hash()
    {
        var a = Credentials.NewSecret(Credentials.ClientSecretPrefix);
        var b = Credentials.NewSecret(Credentials.ClientSecretPrefix);
        Assert.NotEqual(a, b);
        Assert.StartsWith("epcs_", a);
        Assert.True(a.Length > 40);
        Assert.True(Credentials.Matches(a, Credentials.Hash(a)));
        Assert.False(Credentials.Matches(b, Credentials.Hash(a)));
        Assert.Equal(a[^4..], Credentials.Last4(a));
        Assert.Matches("^cl_[0-9a-f]{8}$", Credentials.NewClientId());
    }

    [Fact]
    public void Pkce_s256_matches_the_rfc_7636_example()
    {
        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        Assert.True(Credentials.PkceMatches(verifier, "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM"));
        Assert.False(Credentials.PkceMatches(verifier, "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cX"));
        Assert.False(Credentials.PkceMatches("short", "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM"));
    }

    // ── SSRF guard (API-06, COM-03) ─────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("10.0.0.5", true)]
    [InlineData("10.255.255.255", true)]
    [InlineData("169.254.169.254", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("172.16.3.4", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.1.1", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("224.0.0.1", true)]
    [InlineData("255.255.255.255", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("93.184.216.34", false)]
    [InlineData("::1", true)]
    [InlineData("::", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd00::1", true)]
    [InlineData("::ffff:10.0.0.1", true)]
    [InlineData("::ffff:8.8.8.8", false)]
    [InlineData("64:ff9b::a9fe:a9fe", true)]
    [InlineData("2002:0a00:0001::1", true)]
    [InlineData("2606:4700:4700::1111", false)]
    public void Private_internal_and_metadata_addresses_are_blocked(string ip, bool blocked) =>
        Assert.Equal(blocked, SsrfRules.IsBlocked(IPAddress.Parse(ip)));

    [Theory]
    [InlineData("https://hooks.example.com/epms", null)]
    [InlineData("http://hooks.example.com/epms", "url_not_https")]
    [InlineData("https://user:pw@hooks.example.com/", "url_has_credentials")]
    [InlineData("https://localhost/x", "url_not_allowed")]
    [InlineData("https://api.localhost/x", "url_not_allowed")]
    [InlineData("https://10.0.0.8/x", "url_not_allowed")]
    [InlineData("https://169.254.169.254/latest/meta-data", "url_not_allowed")]
    [InlineData("https://[::1]/x", "url_not_allowed")]
    [InlineData("ftp://example.com/x", "url_not_https")]
    [InlineData("not a url", "url_invalid")]
    [InlineData("", "url_invalid")]
    public void Saas_policy_refuses_insecure_and_internal_urls(string url, string? code) =>
        Assert.Equal(code, SsrfRules.CheckUrl(url, OutboundPolicy.SaaS).Code);

    [Fact]
    public void On_prem_allow_list_opens_private_hosts_and_closes_the_rest()
    {
        var p = new OutboundPolicy(true, false, ["itsm.corp.local", "*.hr.corp", "10.20.0.0/16"], null, []);
        Assert.True(SsrfRules.CheckUrl("https://itsm.corp.local/api", p).Allowed);
        Assert.True(SsrfRules.CheckAddress(IPAddress.Parse("10.1.2.3"), "itsm.corp.local", p).Allowed);
        Assert.True(SsrfRules.CheckAddress(IPAddress.Parse("10.1.2.3"), "sftp.hr.corp", p).Allowed);
        Assert.True(SsrfRules.CheckUrl("https://10.20.1.1/x", p).Allowed);
        Assert.Equal("host_not_allowed", SsrfRules.CheckUrl("https://hooks.example.com/x", p).Code);
        Assert.Equal("host_not_allowed", SsrfRules.CheckUrl("https://10.30.1.1/x", p).Code); // enforced list: not on it
        // HTTP only for an allow-listed host on-prem.
        Assert.True(SsrfRules.CheckUrl("http://itsm.corp.local/api", p).Allowed);
        // The same list in SaaS never opens private addresses.
        var saas = p with { OnPrem = false };
        Assert.False(SsrfRules.CheckAddress(IPAddress.Parse("10.1.2.3"), "itsm.corp.local", saas).Allowed);
    }

    [Fact]
    public async Task Limited_copy_stops_at_the_limit_whatever_the_length_header_says()
    {
        using var small = new MemoryStream(new byte[1000]);
        using var big = new MemoryStream(new byte[300_000]);
        Assert.Equal(1000, await LimitedCopy.CopyAsync(small, new MemoryStream(), 1000, default));
        var sink = new MemoryStream();
        Assert.Equal(-1, await LimitedCopy.CopyAsync(big, sink, 100_000, default));
        Assert.True(sink.Length <= 100_000);
    }

    [Fact]
    public void Teams_token_cache_is_per_tenant_and_secret()
    {
        var a = TeamsApi.CacheKey(Guid.NewGuid(), "app", "s1");
        Assert.NotEqual(a, TeamsApi.CacheKey(Guid.NewGuid(), "app", "s1"));
        var t = Guid.NewGuid();
        Assert.NotEqual(TeamsApi.CacheKey(t, "app", "s1"), TeamsApi.CacheKey(t, "app", "s2"));
        Assert.Equal(TeamsApi.CacheKey(t, "app", "s1"), TeamsApi.CacheKey(t, "app", "s1"));
        Assert.DoesNotContain("s1", TeamsApi.CacheKey(t, "app", "s1"));
    }

    [Fact]
    public void Bi_run_as_needs_the_setters_reporting_scope()
    {
        static Epms.Kernel.Security.ResolvedPrincipal P(string status, params string[] scopes) => new("u", "n", "n", status, false,
            new Dictionary<string, IReadOnlySet<string>> { ["rpt.view"] = scopes.ToHashSet() }, [], []);
        Assert.True(BiRunAs.Covers(P("active", "all"), P("active", "team")));
        Assert.True(BiRunAs.Covers(P("active", "team", "own"), P("active", "team")));
        Assert.False(BiRunAs.Covers(P("active", "team"), P("active", "all")));
        Assert.False(BiRunAs.Covers(P("deactivated", "all"), P("active", "team")));
    }

    [Theory]
    [InlineData("10.1.2.3", true)]
    [InlineData("192.168.10.5", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("::ffff:169.254.169.254", false)]
    public void An_on_prem_proxy_may_be_private_but_never_loopback_or_metadata(string ip, bool allowed) =>
        Assert.Equal(allowed, SsrfRules.ProxyAddressAllowed(IPAddress.Parse(ip)));

    [Fact]
    public async Task Guard_handler_checks_the_resolved_addresses_before_sending()
    {
        var dns = new FakeDns { ["rebind.example.com"] = [IPAddress.Parse("169.254.169.254")], ["ok.example.com"] = [IPAddress.Parse("93.184.216.34")] };
        var sent = 0;
        var guard = new OutboundGuardHandler(OutboundPolicy.SaaS, dns) { InnerHandler = new Stub(() => sent++) };
        using var http = new HttpClient(guard);
        var e = await Assert.ThrowsAsync<OutboundBlockedException>(() => http.GetAsync("https://rebind.example.com/x"));
        Assert.Equal("url_not_allowed", e.Code);
        Assert.Equal(0, sent);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("https://ok.example.com/x")).StatusCode);
        Assert.Equal(1, sent);
        await Assert.ThrowsAsync<OutboundBlockedException>(() => http.GetAsync("http://ok.example.com/x"));
    }

    private sealed class FakeDns : Dictionary<string, IPAddress[]>, IDnsResolver
    {
        public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) => Task.FromResult(TryGetValue(host, out var a) ? a : []);
    }

    private sealed class Stub(Action onSend) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            onSend();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    // ── SCIM filter and PATCH (RFC 7644) ────────────────────────────────────────────────────────────────────────

    private static IReadOnlyList<string> Values(string attr) => attr.ToLowerInvariant() switch
    {
        "username" => ["Sara@Nour.SA"],
        "externalid" => ["00u1"],
        "emails.value" => ["sara@nour.sa", "s@home.example"],
        "active" => ["true"],
        _ => [],
    };

    [Theory]
    [InlineData("userName eq \"sara@nour.sa\"", true)]
    [InlineData("USERNAME EQ \"SARA@NOUR.SA\"", true)]
    [InlineData("userName eq \"other@nour.sa\"", false)]
    [InlineData("externalId eq \"00u1\" and userName sw \"sara\"", true)]
    [InlineData("externalId eq \"x\" or emails.value co \"home\"", true)]
    [InlineData("not (externalId eq \"00u1\")", false)]
    [InlineData("title pr", false)]
    [InlineData("userName pr", true)]
    [InlineData("(externalId eq \"x\" or externalId eq \"00u1\") and active eq true", true)]
    [InlineData("userName ne \"sara@nour.sa\"", false)]
    public void Scim_filters_evaluate_case_insensitively(string filter, bool expected) =>
        Assert.Equal(expected, ScimFilter.Parse(filter).Matches(Values));

    [Theory]
    [InlineData("userName eq")]
    [InlineData("userName xx \"a\"")]
    [InlineData("(userName eq \"a\"")]
    [InlineData("userName eq \"a")]
    [InlineData("userName eq \"a\" garbage")]
    public void Malformed_scim_filters_are_invalid_filter_errors(string filter)
    {
        var e = Assert.Throws<ScimException>(() => ScimFilter.Parse(filter));
        Assert.Equal(400, e.Status);
        Assert.Equal("invalidFilter", e.ScimType);
    }

    [Fact]
    public void Simple_equality_is_detected_for_indexed_lookups()
    {
        Assert.Equal(("userName", "a@b.c"), ScimFilter.Parse("userName eq \"a@b.c\"").SimpleEquality);
        Assert.Null(ScimFilter.Parse("userName sw \"a\"").SimpleEquality);
    }

    [Fact]
    public void Patch_accepts_entra_and_okta_shapes()
    {
        var entra = ScimPatch.Parse(JsonNode.Parse("""
            {"schemas":["urn:ietf:params:scim:api:messages:2.0:PatchOp"],"Operations":[{"op":"Replace","path":"active","value":"False"}]}
            """)!.AsObject());
        Assert.Equal("replace", entra[0].Op);
        Assert.False(ScimPatch.AsBool(entra[0].Value));
        var okta = ScimPatch.Parse(JsonNode.Parse("""{"Operations":[{"op":"replace","value":{"active":false}}]}""")!.AsObject());
        Assert.Null(okta[0].Path);

        var res = new JsonObject { ["userName"] = "a@b.c", ["active"] = true, ["name"] = new JsonObject { ["formatted"] = "A" } };
        ScimService.ApplyUserOp(res, okta[0]);
        Assert.False(res["active"]!.GetValue<bool>());
        ScimService.ApplyUserOp(res, new ScimPatchOp("replace", "name.givenName", JsonValue.Create("Sara")));
        Assert.Equal("Sara", res["name"]!["givenName"]!.GetValue<string>());
        ScimService.ApplyUserOp(res, new ScimPatchOp("replace", "urn:ietf:params:scim:schemas:extension:enterprise:2.0:User:employeeNumber", JsonValue.Create("E1")));
        Assert.Equal("E1", res[ScimSchemas.Enterprise]!["employeeNumber"]!.GetValue<string>());
        ScimService.ApplyUserOp(res, new ScimPatchOp("replace", "emails[type eq \"work\"].value", JsonValue.Create("n@b.c")));
        Assert.Equal("n@b.c", res["emails"]![0]!["value"]!.GetValue<string>());

        Assert.Throws<ScimException>(() => ScimPatch.Parse(JsonNode.Parse("""{"Operations":[{"op":"move","path":"x"}]}""")!.AsObject()));
        Assert.Throws<ScimException>(() => ScimPatch.Parse(JsonNode.Parse("""{"Operations":[]}""")!.AsObject()));
    }

    [Fact]
    public void Scim_user_input_reads_names_email_and_enterprise_fields()
    {
        var u = ScimService.ReadUser(JsonNode.Parse("""
            {"userName":"Sara@nour.sa","externalId":"00u1","active":false,"name":{"givenName":"Sara","familyName":"Al-Harbi"},
             "title":"Analyst","urn:ietf:params:scim:schemas:extension:enterprise:2.0:User":{"employeeNumber":"E-100"}}
            """)!.AsObject());
        Assert.Equal("Sara@nour.sa", u.Email);
        Assert.Equal("Sara Al-Harbi", u.NameEn);
        Assert.False(u.Active);
        Assert.Equal("E-100", u.EmployeeNumber);
        Assert.Throws<ScimException>(() => ScimService.ReadUser(new JsonObject()));
        var byEmail = ScimService.ReadUser(JsonNode.Parse("""{"userName":"sara","emails":[{"value":"x@y.z","primary":true}]}""")!.AsObject());
        Assert.Equal("x@y.z", byEmail.Email);
    }
}
