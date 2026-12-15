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

/// <summary>FS-M17-1: existing tenants' template roles receive grants a template gained later (additive only).</summary>
public sealed class TemplateUpgradeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Every_upgrade_grant_is_in_its_template_and_the_last_upgrade_is_the_current_version()
    {
        var data = TemplateData.Load();
        Assert.NotEmpty(data.Upgrades);
        Assert.Equal(data.Version, data.Upgrades.Max(u => u.Version));
        Assert.Equal(data.Upgrades.Count, data.Upgrades.Select(u => u.Version).Distinct().Count());
        Assert.All(data.Upgrades, u => Assert.True(u.Version > 1));
        foreach (var u in data.Upgrades)
            foreach (var (template, grants) in u.Grants)
                foreach (var (key, scope) in grants)
                    Assert.True(data.Templates[template].TryGetValue(key, out var s) && s == scope, $"v{u.Version} {template}: {key}={scope}");
    }

    [Fact]
    public void Report_building_reaches_policy_admin_and_compliance_roles_seeded_at_version_1()
    {
        var data = TemplateData.Load();
        foreach (var template in new[] { "policy_admin", "compliance" })
        {
            var v1 = data.Templates[template].Where(g => g.Key is not "rpt.build" and not "rpt.schedule").ToDictionary();
            var missing = data.MissingGrants(template, 1, v1);
            Assert.Equal("all", missing["rpt.build"]);
            Assert.Equal("all", missing["rpt.schedule"]);
            Assert.Empty(data.MissingGrants(template, data.Version, v1));
        }
        Assert.Empty(data.MissingGrants("employee", 1, data.Templates["employee"]));
    }

    [Fact]
    public void A_key_the_admin_removed_at_the_roles_version_is_never_re_added()
    {
        // Security review: admin removed rpt.view from Compliance at v1; v2 adds rpt.build/rpt.schedule. Only those two are added.
        var data = TemplateData.Load();
        var atV1 = data.Templates["compliance"].Where(g => g.Key is not "rpt.build" and not "rpt.schedule" and not "rpt.view").ToDictionary();
        var role = Role.Create("compliance", "C", "م", null, null, atV1, Now, "compliance", 1);
        var added = role.UpgradeTemplate(data.MissingGrants("compliance", role.TemplateVersion, role.Grants), data.Version, Now);
        Assert.Equal(["rpt.build", "rpt.schedule"], added.Keys.Order());
        Assert.False(role.Grants.ContainsKey("rpt.view"));
        // A second run at the new version adds nothing.
        Assert.Empty(data.MissingGrants("compliance", role.TemplateVersion, role.Grants));
    }

    [Fact]
    public void A_template_role_without_a_recorded_version_gets_nothing()
    {
        var data = TemplateData.Load();
        Assert.Empty(data.MissingGrants("compliance", null, new Dictionary<string, string>()));
    }

    [Fact]
    public void Upgrade_is_additive_keeps_tenant_scopes_and_removals_and_bumps_the_version()
    {
        var data = new TemplateData
        {
            Version = 3,
            Templates = new Dictionary<string, IReadOnlyDictionary<string, string>>(),
            Metas = new Dictionary<string, TemplateData.Meta>(),
            JitTemplate = "x", ExternalTemplate = "x", BaselineTemplate = "x",
            Upgrades =
            [
                new(2, new Dictionary<string, IReadOnlyDictionary<string, string>> { ["t"] = new Dictionary<string, string> { ["a.new"] = "all", ["b.kept"] = "all" } }),
                new(3, new Dictionary<string, IReadOnlyDictionary<string, string>> { ["t"] = new Dictionary<string, string> { ["c.later"] = "team" } }),
            ],
        };
        // The tenant narrowed b.kept to "own", added a custom key and removed a version-1 key (not in any upgrade).
        var role = Role.Create("t", "T", "ت", null, null, new Dictionary<string, string> { ["b.kept"] = "own", ["custom.extra"] = "all" }, Now, "t", 1);
        var added = role.UpgradeTemplate(data.MissingGrants("t", role.TemplateVersion, role.Grants), data.Version, Now);

        Assert.Equal(new Dictionary<string, string> { ["a.new"] = "all", ["c.later"] = "team" }, added);
        Assert.Equal("own", role.Grants["b.kept"]);
        Assert.Equal("all", role.Grants["custom.extra"]);
        Assert.Equal(3, role.TemplateVersion);
        Assert.Equal(2, role.Version);
        // A role already at version 2 only gets version 3's grants; a current role gets nothing.
        Assert.Equal(["c.later"], data.MissingGrants("t", 2, new Dictionary<string, string>()).Keys);
        Assert.Empty(data.MissingGrants("t", 3, new Dictionary<string, string>()));
    }
}
