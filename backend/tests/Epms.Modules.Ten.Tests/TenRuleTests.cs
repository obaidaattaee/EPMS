using Epms.Kernel.Tenancy;
using Epms.Modules.Ten.Application;
using Epms.Modules.Ten.Domain;
using Epms.Modules.Ten.Infrastructure;

namespace Epms.Modules.Ten.Tests;

/// <summary>M19 §12 unit level: subdomains, quota thresholds, plan vs override, grant windows, exact confirm name, platform audit chain.</summary>
public sealed class TenRuleTests
{
    [Theory]
    [InlineData("nour", null)]
    [InlineData("acme-2", null)]
    [InlineData("abc", null)]
    [InlineData("www", "reserved")]
    [InlineData("api", "reserved")]
    [InlineData("admin", "reserved")]
    [InlineData("operator", "reserved")]
    [InlineData("ab", "invalid")]
    [InlineData("Acme", "invalid")]
    [InlineData("-acme", "invalid")]
    [InlineData("acme-", "invalid")]
    [InlineData("ac--me", "invalid")]
    [InlineData("ac.me", "invalid")]
    [InlineData("ac_me", "invalid")]
    [InlineData(" acme", "invalid")]
    [InlineData("", "invalid")]
    [InlineData(null, "invalid")]
    [InlineData("abcdefghijklmnopqrstuvwxyz12345", "invalid")] // 31 characters
    public void Subdomain_rules(string? name, string? expected) => Assert.Equal(expected, SubdomainRules.Check(name));

    [Fact]
    public void Thirty_character_subdomain_is_allowed() => Assert.Null(SubdomainRules.Check(new string('a', 30)));

    [Theory]
    [InlineData("policies.nour.example", null)]
    [InlineData("policies.nour.localhost", "reserved")]
    [InlineData("nour.localhost", "reserved")]
    [InlineData("not a domain", "invalid")]
    [InlineData("-bad.example", "invalid")]
    [InlineData("localhost", "invalid")]
    public void Custom_domain_rules(string domain, string? expected) => Assert.Equal(expected, CustomDomainRules.Check(domain, ["localhost"]));

    [Theory]
    [InlineData(79, 100, new int[0])]
    [InlineData(80, 100, new[] { 80 })]
    [InlineData(99, 100, new[] { 80 })]
    [InlineData(100, 100, new[] { 80, 100 })]
    [InlineData(130, 100, new[] { 80, 100 })]
    public void Thresholds_reached(long used, long limit, int[] expected) => Assert.Equal(expected, QuotaMath.Reached(new QuotaUse("users", used, limit)));

    [Fact]
    public void Unlimited_quota_never_alerts() => Assert.Empty(QuotaMath.Reached(new QuotaUse("users", 1_000_000, null)));

    [Fact]
    public void An_open_alert_is_not_raised_again()
    {
        var use = new QuotaUse("users", 85, 100);
        Assert.Equal([80], QuotaMath.Diff(use, []).Raise);
        var (raise, clear) = QuotaMath.Diff(use, [80]);
        Assert.Empty(raise); // the next daily run doesn't repeat it
        Assert.Empty(clear);
    }

    [Fact]
    public void Dropping_below_clears_the_alert_so_it_can_fire_again_later()
    {
        var (raise, clear) = QuotaMath.Diff(new QuotaUse("users", 50, 100), [80, 100]);
        Assert.Empty(raise);
        Assert.Equal([80, 100], clear);
    }

    [Theory]
    [InlineData(2, 3, 1, false)]  // 2 users + 1 = 3: allowed
    [InlineData(3, 3, 1, true)]   // the 4th user: refused
    [InlineData(10, null, 1, false)]
    [InlineData(40, 50, 11, true)] // bytes that would pass the limit
    [InlineData(40, 50, 10, false)]
    public void Create_blocking(long used, int? limit, long adding, bool blocks) => Assert.Equal(blocks, QuotaMath.Blocks(used, limit, adding));

    [Fact]
    public void Override_wins_over_the_plan_and_is_tagged()
    {
        var plan = new Dictionary<string, bool> { [FeatureKeys.AiAssistant] = true, [FeatureKeys.Exceptions] = true };
        var overrides = new Dictionary<string, (bool, string)> { [FeatureKeys.AiAssistant] = (false, "Customer asked") };
        var flags = FeatureResolution.Resolve(plan, overrides).ToDictionary(f => f.Key);
        Assert.False(flags[FeatureKeys.AiAssistant].Enabled);
        Assert.True(flags[FeatureKeys.AiAssistant].Overridden);
        Assert.True(flags[FeatureKeys.AiAssistant].PlanEnabled);
        Assert.True(flags[FeatureKeys.Exceptions].Enabled);
        Assert.False(flags[FeatureKeys.Exceptions].Overridden);
        Assert.False(flags[FeatureKeys.Byok].Enabled); // unknown to the plan: off
        Assert.Equal(FeatureKeys.All.Count, flags.Count);
    }

    [Fact]
    public void Override_equal_to_the_plan_is_not_an_override()
    {
        var flags = FeatureResolution.Resolve(new Dictionary<string, bool> { [FeatureKeys.Violations] = true },
            new Dictionary<string, (bool, string)> { [FeatureKeys.Violations] = (true, "x") }).ToDictionary(f => f.Key);
        Assert.False(flags[FeatureKeys.Violations].Overridden);
    }

    [Fact]
    public void Grant_window_is_start_inclusive_end_exclusive()
    {
        var now = new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);
        var (s, e) = GrantWindow.Open(now, 2);
        Assert.Equal(now.AddHours(2), e);
        Assert.True(GrantWindow.IsActive("approved", s, e, now));
        Assert.True(GrantWindow.IsActive("approved", s, e, e.AddTicks(-1)));
        Assert.False(GrantWindow.IsActive("approved", s, e, e));
        Assert.False(GrantWindow.IsActive("approved", s, e, s.AddTicks(-1)));
        Assert.False(GrantWindow.IsActive("pending", s, e, now));
        Assert.False(GrantWindow.IsActive("revoked", s, e, now));
        Assert.Equal(120, GrantWindow.RemainingMinutes("approved", s, e, now));
        Assert.Null(GrantWindow.RemainingMinutes("approved", s, e, e));
        Assert.Equal("expired", GrantWindow.Effective("approved", e, e));
        Assert.Equal("approved", GrantWindow.Effective("approved", e, now));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(24)]
    public void Only_2_4_or_8_hour_windows(int hours) => Assert.Throws<ArgumentOutOfRangeException>(() => GrantWindow.Open(DateTimeOffset.UtcNow, hours));

    [Theory]
    [InlineData("Acme Industries", true)]
    [InlineData("acme industries", false)]
    [InlineData("Acme Industries ", false)]
    [InlineData(" Acme Industries", false)]
    [InlineData("Acme", false)]
    [InlineData(null, false)]
    public void Confirm_name_is_exact(string? typed, bool ok) => Assert.Equal(ok, ConfirmName.Matches(typed, "Acme Industries"));

    [Fact]
    public void Usable_statuses() => Assert.Equal(["active", "trial"], TenantStatuses.All.Where(TenantStatuses.Usable));

    [Fact]
    public void Platform_audit_hash_covers_every_field()
    {
        var at = new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);
        var tid = Guid.NewGuid();
        var h = PlatformAudit.Hash(null, 1, tid, "operator:faris", "operator", "tenant.created", "tenant", "x", "{\"a\":1}", null, at);
        Assert.Equal(h, PlatformAudit.Hash(null, 1, tid, "operator:faris", "operator", "tenant.created", "tenant", "x", "{\"a\":1}", null, at));
        Assert.NotEqual(h, PlatformAudit.Hash(null, 2, tid, "operator:faris", "operator", "tenant.created", "tenant", "x", "{\"a\":1}", null, at));
        Assert.NotEqual(h, PlatformAudit.Hash(null, 1, tid, "operator:lama", "operator", "tenant.created", "tenant", "x", "{\"a\":1}", null, at));
        Assert.NotEqual(h, PlatformAudit.Hash(null, 1, tid, "operator:faris", "operator", "tenant.created", "tenant", "x", "{\"a\":2}", null, at));
        Assert.NotEqual(h, PlatformAudit.Hash([1], 1, tid, "operator:faris", "operator", "tenant.created", "tenant", "x", "{\"a\":1}", null, at));
    }

    [Fact]
    public void Canonical_json_sorts_keys() =>
        Assert.Equal(PlatformAudit.Canonical(new { b = 1, a = new { d = 2, c = 3 } }), PlatformAudit.Canonical(System.Text.Json.Nodes.JsonNode.Parse("{\"a\":{\"c\":3,\"d\":2},\"b\":1}")));

    [Fact]
    public void Termination_tracker_steps()
    {
        Assert.Equal(["active", "pending", "pending", "pending"], TenantQueries.TerminationSteps("exporting", false, false).Select(s => s.Status));
        Assert.Equal(["done", "active", "pending", "pending"], TenantQueries.TerminationSteps("retention", true, false).Select(s => s.Status));
        Assert.Equal(["done", "done", "done", "done"], TenantQueries.TerminationSteps("purged", true, true).Select(s => s.Status));
        Assert.Equal("blocked", TenantQueries.TerminationSteps("blocked", true, false)[1].Status);
    }

    [Fact]
    public void Certificate_signature_is_deterministic_and_pdf_renders()
    {
        var id = Guid.NewGuid();
        var at = DateTimeOffset.UtcNow;
        Assert.Equal(DeletionCertificate.SignatureOf(id, "acme", at, "abc", 10), DeletionCertificate.SignatureOf(id, "acme", at, "abc", 10));
        Assert.NotEqual(DeletionCertificate.SignatureOf(id, "acme", at, "abc", 10), DeletionCertificate.SignatureOf(id, "acme", at, "abd", 10));
        var pdf = DeletionCertificate.Render(id, "acme", "Acme Industries", "ksa", "operator:faris", at, at, new string('a', 64), 1234);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
    }

    [Theory]
    [InlineData("/tenants", "/tenants")]
    [InlineData("/tenants/0190c0de-0000-7000-8000-000000000001?modal=term", "/tenants/0190c0de-0000-7000-8000-000000000001?modal=term")]
    [InlineData("/", "/")]
    [InlineData("//evil", "/")]
    [InlineData("//evil.example", "/")]
    [InlineData("/\\evil", "/")]
    [InlineData("/\t/evil", "/")]
    [InlineData("/\n/evil", "/")]
    [InlineData("/%09/evil", "/")]
    [InlineData("/%2F/evil", "/")]
    [InlineData("/%5Cevil", "/")]
    [InlineData("/ /evil", "/")]
    [InlineData("https://evil", "/")]
    [InlineData("https://evil.example", "/")]
    [InlineData("javascript:alert(1)", "/")]
    [InlineData("evil", "/")]
    [InlineData("", "/")]
    [InlineData(null, "/")]
    [InlineData("/somewhere-else", "/")] // not an operator console page
    public void Operator_return_urls_stay_on_known_console_pages(string? url, string expected) => Assert.Equal(expected, Endpoints.TenEndpoints.SafeReturnUrl(url));

    [Theory]
    [InlineData("/documents/1?tab=x", true)]
    [InlineData("/", true)]
    [InlineData("//evil", false)]
    [InlineData("/\\evil", false)]
    [InlineData("/\t/evil", false)]
    [InlineData("/%09/evil", false)]
    [InlineData("/%0d%0a/evil", false)]
    [InlineData("https://evil", false)]
    [InlineData("/\u00a0/evil", false)]
    public void Tenant_bff_return_urls_are_local_paths_only(string url, bool ok) => Assert.Equal(ok, Epms.Kernel.Api.LocalUrl.IsSafe(url));

    [Theory]
    [InlineData("Policies.Nour.Example.", "policies.nour.example")]
    [InlineData(" policies.nour.example ", "policies.nour.example")]
    [InlineData("سياسات.example", "xn--mgbaj7ab0l.example")]
    public void Custom_domains_are_compared_in_canonical_form(string input, string expected) => Assert.Equal(expected, CustomDomainRules.Normalize(input));

    private const string Challenge = "_epms-challenge.policies.nour.example";

    private static byte[] Name(string name)
    {
        var b = new List<byte>();
        foreach (var l in name.Split('.')) { b.Add((byte)l.Length); b.AddRange(System.Text.Encoding.ASCII.GetBytes(l)); }
        b.Add(0);
        return [.. b];
    }

    private static byte[] Rr(byte[] owner, ushort type, byte[] rdata, ushort cls = 1) =>
        [.. owner, (byte)(type >> 8), (byte)type, (byte)(cls >> 8), (byte)cls, 0, 0, 0, 60, (byte)(rdata.Length >> 8), (byte)rdata.Length, .. rdata];

    private static byte[] Txt(params string[] parts) =>
        [.. parts.SelectMany(p => new[] { (byte)p.Length }.Concat(System.Text.Encoding.ASCII.GetBytes(p)))];

    /// <summary>A response: header (id, flags, 1 question, n answers), the question, then the answer records.</summary>
    private static byte[] Response(ushort id, string question, ushort qtype = 16, ushort flags = 0x8180, params byte[][] answers) =>
        [(byte)(id >> 8), (byte)id, (byte)(flags >> 8), (byte)flags, 0, 1, 0, (byte)answers.Length, 0, 0, 0, 0,
         .. Name(question), (byte)(qtype >> 8), (byte)qtype, 0, 1, .. answers.SelectMany(x => x)];

    private static readonly byte[] Ptr = [0xC0, 0x0C]; // compression pointer to the question name

    [Fact]
    public void Dns_txt_answer_for_the_question_is_read_joined_and_compressed_names_followed()
    {
        var q = DnsWire.TxtQuery(0x1234, Challenge);
        Assert.Equal(0x12, q[0]);
        var msg = Response(0x1234, Challenge, answers: Rr(Ptr, 16, Txt("epms-ve", "rify=token")));
        Assert.Equal(["epms-verify=token"], DnsWire.ParseTxt(msg, 0x1234, Challenge.ToUpperInvariant() + "."));
    }

    [Fact]
    public void Dns_packets_with_another_id_flags_or_question_are_ignored()
    {
        var ok = Rr(Ptr, 16, Txt("epms-verify=token"));
        Assert.Null(DnsWire.ParseTxt(Response(0x1234, Challenge, answers: ok), 0x9999, Challenge));               // wrong id
        Assert.Null(DnsWire.ParseTxt(Response(0x1234, Challenge, flags: 0x0100, answers: ok), 0x1234, Challenge)); // not a response
        Assert.Null(DnsWire.ParseTxt(Response(0x1234, Challenge, flags: 0x8380, answers: ok), 0x1234, Challenge)); // truncated (TC)
        Assert.Null(DnsWire.ParseTxt(Response(0x1234, "_epms-challenge.evil.example", answers: ok), 0x1234, Challenge)); // other name
        Assert.Null(DnsWire.ParseTxt(Response(0x1234, Challenge, qtype: 1, answers: ok), 0x1234, Challenge));     // type A, not TXT
        Assert.Null(DnsWire.ParseTxt([.. Response(0x1234, Challenge, answers: ok)[..^3]], 0x1234, Challenge));    // cut short
        Assert.Empty(DnsWire.ParseTxt(Response(0x1234, Challenge, flags: 0x8183), 0x1234, Challenge)!);            // NXDOMAIN: no records
    }

    [Fact]
    public void Dns_answers_owned_by_other_names_are_dropped_but_the_cname_chain_is_followed()
    {
        // A record for another owner name in the answer section is not this domain's proof.
        var foreign = Rr(Name("_epms-challenge.evil.example"), 16, Txt("epms-verify=token"));
        Assert.Empty(DnsWire.ParseTxt(Response(0x1234, Challenge, answers: foreign), 0x1234, Challenge)!);
        // challenge → CNAME → verify.provider.example, which owns the TXT: accepted.
        var cname = Rr(Ptr, 5, Name("verify.provider.example"));
        var target = Rr(Name("verify.provider.example"), 16, Txt("epms-verify=token"));
        Assert.Equal(["epms-verify=token"], DnsWire.ParseTxt(Response(0x1234, Challenge, answers: [cname, target]), 0x1234, Challenge));
        // A TXT for a name the chain never reached stays out, even next to a CNAME.
        Assert.Empty(DnsWire.ParseTxt(Response(0x1234, Challenge, answers: [cname, foreign]), 0x1234, Challenge)!);
        // Wrong class (CH) is ignored.
        Assert.Empty(DnsWire.ParseTxt(Response(0x1234, Challenge, answers: Rr(Ptr, 16, Txt("epms-verify=token"), cls: 3)), 0x1234, Challenge)!);
    }

    [Fact]
    public void Dns_answers_only_from_the_queried_server_and_two_lookups_must_agree()
    {
        var server = System.Net.IPAddress.Parse("10.0.0.53");
        Assert.True(DnsWire.FromServer(new System.Net.IPEndPoint(server, 53), server));
        Assert.True(DnsWire.FromServer(new System.Net.IPEndPoint(server.MapToIPv6(), 53), server));
        Assert.False(DnsWire.FromServer(new System.Net.IPEndPoint(System.Net.IPAddress.Parse("10.0.0.66"), 53), server)); // spoofed source
        Assert.False(DnsWire.FromServer(new System.Net.IPEndPoint(server, 5353), server));                                // wrong port
        Assert.True(DnsWire.Consistent(["a", "b"], ["b", "a"]));
        Assert.False(DnsWire.Consistent(["epms-verify=token"], ["epms-verify=other"]));
        Assert.False(DnsWire.Consistent(["a"], ["a", "b"]));
    }
}
