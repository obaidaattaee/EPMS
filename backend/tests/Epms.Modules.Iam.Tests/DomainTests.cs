using System.Net;
using Epms.Modules.Iam.Application;
using Epms.Modules.Iam.Domain;
using Epms.Modules.Iam.Infrastructure;

namespace Epms.Modules.Iam.Tests;

public sealed class PermissionMathTests
{
    private static IReadOnlyDictionary<string, string> G(params (string K, string S)[] g) => g.ToDictionary(x => x.K, x => x.S);

    [Fact]
    public void Union_keeps_the_broadest_scope_per_permission()
    {
        var u = PermissionMath.Union([G(("doc.edit", "own"), ("rpt.view", "team")), G(("doc.edit", "all")), G(("rpt.view", "own"))]);
        Assert.Equal(["all"], u["doc.edit"]);
        Assert.Equal(["team"], u["rpt.view"]);
    }

    [Fact]
    public void Same_rank_scopes_are_both_kept()
    {
        var u = PermissionMath.Union([G(("att.attest", "aud")), G(("att.attest", "asg"))]);
        Assert.Equal(new HashSet<string> { "aud", "asg" }, u["att.attest"]);
    }

    [Fact]
    public void Covers_needs_every_grant_at_equal_or_broader_scope()
    {
        var holder = PermissionMath.Union([G(("doc.edit", "all"), ("rpt.view", "team"))]);
        Assert.True(PermissionMath.Covers(holder, G(("doc.edit", "own"))));
        Assert.True(PermissionMath.Covers(holder, G(("rpt.view", "own"))));
        Assert.False(PermissionMath.Covers(holder, G(("rpt.view", "all"))));
        Assert.False(PermissionMath.Covers(holder, G(("users.manage", "all"))));
    }
}

public sealed class SodRuleTests
{
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), M = Guid.NewGuid();

    [Fact]
    public void Editor_cannot_approve_own_version() =>
        Assert.Equal("author_or_editor", SodRules.CanApproveVersion(true, A, [A, B]).Reason);

    [Fact]
    public void Policy_off_allows_and_says_so()
    {
        var d = SodRules.CanApproveVersion(false, A, [A]);
        Assert.True(d.Allowed);
        Assert.Equal("sod_disabled", d.Reason);
    }

    [Fact]
    public void Exception_rules_cover_requester_and_lone_manager()
    {
        Assert.Equal("requester", SodRules.CanApproveException(true, A, A, M, true).Reason);
        Assert.Equal("denied_alone", SodRules.CanApproveException(true, M, A, M, false).Reason);
        Assert.True(SodRules.CanApproveException(true, M, A, M, true).Allowed);
        Assert.True(SodRules.CanApproveException(true, B, A, M, false).Allowed);
    }
}

public sealed class CidrTests
{
    [Theory]
    [InlineData("10.0.0.0/8", "10.20.30.40", true)]
    [InlineData("10.0.0.0/8", "11.0.0.1", false)]
    [InlineData("192.168.1.5", "192.168.1.5", true)]
    [InlineData("2001:db8::/32", "2001:db8::1", true)]
    [InlineData("2001:db8::/32", "10.0.0.1", false)]
    public void Contains(string cidr, string ip, bool expected)
    {
        Assert.True(CidrBlock.TryParse(cidr, out var b));
        Assert.Equal(expected, b!.Contains(IPAddress.Parse(ip)));
    }

    [Fact]
    public void Parse_list_reports_invalid_line_numbers()
    {
        var (blocks, bad) = CidrBlock.ParseList(["10.0.0.0/8", "", "300.1.1.1/8", "10.0.0.0/33", "172.16.0.0/12"]);
        Assert.Equal(2, blocks.Count);
        Assert.Equal([3, 4], bad);
    }

    [Fact]
    public void Empty_allow_list_allows_everyone()
    {
        Assert.True(CidrBlock.Allowed([], IPAddress.Loopback));
        CidrBlock.TryParse("10.0.0.0/8", out var b);
        Assert.False(CidrBlock.Allowed([b!], IPAddress.Parse("8.8.8.8")));
        Assert.False(CidrBlock.Allowed([b!], null));
    }
}

public sealed class AdminAndSessionTests
{
    [Fact]
    public void Admin_needs_both_roles_and_users_manage()
    {
        var both = new Dictionary<string, IReadOnlySet<string>> { ["roles.manage"] = new HashSet<string> { "all" }, ["users.manage"] = new HashSet<string> { "all" } };
        var one = new Dictionary<string, IReadOnlySet<string>> { ["users.manage"] = new HashSet<string> { "all" } };
        Assert.True(LastAdminGuard.IsAdmin(both));
        Assert.False(LastAdminGuard.IsAdmin(one));
        Assert.False(LastAdminGuard.StillHasAdmin([one]));
    }

    [Fact]
    public void Oldest_sessions_are_evicted_beyond_the_limit()
    {
        var now = DateTimeOffset.UtcNow;
        var s = Enumerable.Range(0, 5).Select(i => (Guid.NewGuid(), now.AddMinutes(i))).ToList();
        var evict = SessionLimit.ToEvict(s, 3);
        Assert.Equal(new HashSet<Guid> { s[0].Item1, s[1].Item1 }, evict.ToHashSet());
    }

    [Theory]
    [InlineData("Sara Al-Qahtani", "SQ")]
    [InlineData("Dr. Faisal Al-Shehri", "FS")]
    [InlineData("Lina Haddad", "LH")]
    [InlineData("Madonna", "M")]
    public void Initials(string name, string expected) => Assert.Equal(expected, UserDirectory.Initials(name));
}

public sealed class SeedDataTests
{
    [Fact]
    public void Every_template_grant_is_in_the_catalogue_with_an_allowed_scope()
    {
        var data = TemplateData.Load();
        var catalogue = new PermissionCatalogue();
        foreach (var (template, grants) in data.Templates)
            foreach (var (key, scope) in grants)
                Assert.True(catalogue.Allows(key, scope), $"{template}: {key}={scope}");
        Assert.All(data.Templates.Keys, k => Assert.True(data.Metas.ContainsKey(k), k));
        Assert.Contains(data.JitTemplate, data.Templates.Keys);
        Assert.Contains(data.ExternalTemplate, data.Templates.Keys);
        Assert.Contains(data.BaselineTemplate, data.Templates.Keys);
    }

    [Fact]
    public void Every_catalogue_permission_has_both_languages_and_a_known_group()
    {
        var c = new PermissionCatalogue();
        var groups = c.Groups.Select(g => g.Key).ToHashSet();
        Assert.All(c.Permissions, p =>
        {
            Assert.Contains(p.Group, groups);
            Assert.False(string.IsNullOrWhiteSpace(p.LabelAr));
            Assert.False(string.IsNullOrWhiteSpace(p.DescriptionAr));
            Assert.NotEmpty(p.Scopes);
        });
    }
}
