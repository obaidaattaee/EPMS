using System.Security.Cryptography;
using Epms.Kernel;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Files;
using Epms.Kernel.Imports;
using Epms.Kernel.Search;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Microsoft.Extensions.Options;

namespace Epms.Kernel.Tests.Unit;

public sealed class TenantHostParserTests
{
    private static readonly string[] Bases = ["localhost", "epms.example"];

    [Theory]
    [InlineData("nour.localhost:5173", "nour")]
    [InlineData("NOUR.localhost", "nour")]
    [InlineData("test-b.localhost:8080", "test-b")]
    [InlineData("acme.epms.example", "acme")]
    public void Resolves_subdomain(string host, string slug) => Assert.Equal(slug, TenantHostParser.SlugFromHost(host, Bases));

    [Theory]
    [InlineData("localhost:5173")]
    [InlineData("a.b.localhost")]
    [InlineData("-bad.localhost")]
    [InlineData("evil.com")]
    [InlineData("policies.customer.com")] // custom domain placeholder (M19)
    [InlineData("[::1]:8080")]
    [InlineData("")]
    [InlineData(null)]
    public void Rejects_non_tenant_hosts(string? host) => Assert.Null(TenantHostParser.SlugFromHost(host, Bases));
}

public sealed class AuditHasherTests
{
    private static AuditRow Row(long seq, string? after = "{\"b\":1,\"a\":\"x\"}") => new(
        Guid.Parse("018f0000-0000-7000-8000-000000000001"), seq, "u01", "user", "sample.item.created", "sample.item", "42",
        null, after, "10.0.0.1", "ua", "trace", new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Chain_links_previous_hash()
    {
        var h1 = AuditHasher.Hash(null, Row(1));
        var h2 = AuditHasher.Hash(h1, Row(2));
        Assert.Equal(32, h1.Length);
        Assert.NotEqual(h1, h2);
        Assert.NotEqual(h2, AuditHasher.Hash(null, Row(2))); // depends on prev
    }

    [Fact]
    public void Canonical_json_is_key_order_independent()
    {
        Assert.Equal(AuditHasher.Hash(null, Row(1, "{\"b\":1,\"a\":\"x\"}")), AuditHasher.Hash(null, Row(1, "{ \"a\": \"x\", \"b\": 1 }")));
    }

    [Fact]
    public void Any_change_breaks_the_hash()
    {
        var original = AuditHasher.Hash(null, Row(1));
        Assert.NotEqual(original, AuditHasher.Hash(null, Row(1) with { ObjectId = "43" }));
        Assert.NotEqual(original, AuditHasher.Hash(null, Row(1, "{\"b\":2,\"a\":\"x\"}")));
    }

    [Fact]
    public void Truncates_to_postgres_microseconds()
    {
        var t = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(1234567);
        Assert.Equal(0, AuditHasher.TruncateToMicros(t).UtcTicks % 10);
    }
}

public sealed class CursorTests
{
    private sealed record C(DateTimeOffset At, Guid Id);

    [Fact]
    public void Round_trips()
    {
        var c = new C(DateTimeOffset.UnixEpoch, Guid.NewGuid());
        Assert.Equal(c, Cursor.Decode<C>(Cursor.Encode(c)));
        Assert.Null(Cursor.Decode<C>(null));
    }

    [Fact]
    public void Invalid_cursor_is_400() =>
        Assert.Equal("invalid_cursor", Assert.Throws<EpmsProblemException>(() => Cursor.Decode<C>("@@@")).Code);

    [Theory]
    [InlineData(null, 50)]
    [InlineData(0, 1)]
    [InlineData(1000, 200)]
    [InlineData(25, 25)]
    public void Limit_is_capped(int? input, int expected) => Assert.Equal(expected, Cursor.Limit(input));
}

public sealed class PermissionTests
{
    private static readonly RoleTemplates Templates = RoleTemplates.Load();

    [Fact]
    public void Templates_cover_the_ten_srs_roles_and_only_known_keys()
    {
        Assert.Equal(10, Templates.Templates.Count);
        foreach (var (_, perms) in Templates.Templates)
            Assert.All(perms.Keys, k => Assert.Contains(k, Templates.PermissionKeys));
    }

    [Fact]
    public void Effective_permissions_are_the_union_of_scopes()
    {
        var u = Templates.Union(["employee", "manager"]);
        Assert.Equal(new[] { "own", "team" }, u["att.view_status"].Order());
        Assert.False(u.ContainsKey("doc.edit"));
    }

    [Fact]
    public void Service_checks_permission_and_scope()
    {
        var user = new CurrentUser();
        user.SignIn("u03", null, null, Templates.Union(["author"]), ["author"]);
        var svc = new PermissionService(user);
        Assert.True(svc.HasAnyScope("doc.edit", Scope.Own));
        Assert.False(svc.HasAnyScope("doc.edit", Scope.All));
        Assert.Throws<ForbiddenException>(() => svc.Require("pub.publish_retire"));
        Assert.True(ScopeFilter.Decide(svc, "doc.view_published").All);
        var own = ScopeFilter.Decide(svc, "doc.view_drafts");
        Assert.False(own.All);
        Assert.True(own.Includes(Scope.Own));
        Assert.True(ScopeFilter.Decide(svc, "vio.manage_cases").None);
    }

    [Fact]
    public void Anonymous_is_401() =>
        Assert.Equal(401, Assert.Throws<EpmsProblemException>(() => new PermissionService(new CurrentUser()).Require("self.service")).Status);
}

public sealed class CryptoAndSigningTests
{
    private sealed class FakeClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
    }

    [Fact]
    public void Aes_gcm_round_trip_and_tamper_detection()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var data = "%PDF-1.7 hello"u8.ToArray();
        var cipher = Crypto.Encrypt(key, data);
        Assert.False(cipher.AsSpan().IndexOf("%PDF"u8) >= 0);
        Assert.Equal(data, Crypto.Decrypt(key, cipher));
        cipher[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => Crypto.Decrypt(key, cipher));
    }

    [Fact]
    public void Signed_url_expires()
    {
        var clock = new FakeClock();
        var opts = Options.Create(new KernelOptions { Crypto = { UrlSigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) } });
        var signer = new UrlSigner(opts, clock);
        var (tenant, file) = (Guid.NewGuid(), Guid.NewGuid());
        var (query, exp) = signer.Sign("download", tenant, file, TimeSpan.FromMinutes(5));
        var parts = System.Web.HttpUtility.ParseQueryString(query);
        var e = long.Parse(parts["exp"]!);
        Assert.Null(signer.Validate("download", tenant, file, e, parts["sig"]));
        Assert.Equal("forbidden", signer.Validate("upload", tenant, file, e, parts["sig"]));      // wrong purpose
        Assert.Equal("forbidden", signer.Validate("download", Guid.NewGuid(), file, e, parts["sig"])); // other tenant
        clock.UtcNow = exp.AddSeconds(1);
        Assert.Equal("link_expired", signer.Validate("download", tenant, file, e, parts["sig"]));
    }
}

public sealed class ImportUnitTests
{
    [Fact]
    public void Csv_parser_handles_quotes_commas_and_newlines()
    {
        var rows = Tabular.ReadCsv("a,b\r\n\"x, y\",\"he said \"\"hi\"\"\"\n\"multi\nline\",z\n");
        Assert.Equal(3, rows.Count);
        Assert.Equal("x, y", rows[1][0]);
        Assert.Equal("he said \"hi\"", rows[1][1]);
        Assert.Equal("multi\nline", rows[2][0]);
    }

    [Theory]
    [InlineData(ImportFieldType.Integer, "12", true)]
    [InlineData(ImportFieldType.Integer, "1.5", false)]
    [InlineData(ImportFieldType.Email, "a@b.co", true)]
    [InlineData(ImportFieldType.Email, "nope", false)]
    [InlineData(ImportFieldType.Date, "2026-12-04", true)]
    [InlineData(ImportFieldType.Boolean, "نعم", true)]
    public void Field_type_checks(ImportFieldType type, string value, bool ok) =>
        Assert.Equal(ok, FieldChecks.Check(new ImportField("f", "F", "ف", true, type), value) is null);

    [Fact]
    public void Required_and_length_errors_are_bilingual()
    {
        var e = FieldChecks.Check(new ImportField("name", "Name", "الاسم", true), " ")!;
        Assert.Equal("required", e.Code);
        Assert.Contains("الاسم", e.MessageAr);
        Assert.Equal("too_long", FieldChecks.Check(new ImportField("n", "N", "ن", false, MaxLength: 3), "abcd")!.Code);
    }
}

public sealed class SearchNamingTests
{
    [Fact]
    public void Index_name_contains_tenant_and_module()
    {
        var t = Guid.Parse("018f0000-0000-7000-8000-0000000000aa");
        Assert.Equal("epms-018f00000000700080000000000000aa-lib", SearchIndexNames.For("epms", t, "LIB"));
    }

    [Fact]
    public void Principals_follow_permissions_not_roles()
    {
        var user = new CurrentUser();
        user.SignIn("u01", null, null, RoleTemplates.Load().Union(["employee"]), ["employee"]);
        var p = new DefaultSearchPrincipalProvider(user).PrincipalsOfCurrentUser();
        Assert.Contains("user:u01", p);
        Assert.Contains("perm:doc.view_published", p);
        Assert.DoesNotContain(p, x => x.Contains("employee"));
        Assert.Empty(new DefaultSearchPrincipalProvider(new CurrentUser()).PrincipalsOfCurrentUser());
    }
}

public sealed class CalendarTests
{
    private sealed class FixedTenant(TenantInfo t) : ITenantContext
    {
        public TenantInfo? Tenant => t;
        public bool HasTenant => true;
        public Guid TenantId => t.Id;
        public void Set(TenantInfo tenant) { }
    }

    private sealed class Clock(DateTimeOffset now) : IClock { public DateTimeOffset UtcNow => now; }

    [Fact]
    public void Uses_tenant_time_zone_and_ksa_weekend()
    {
        var tenant = new TenantInfo(Guid.NewGuid(), "nour", "N", "ن", "ksa", "shared", "active", "Asia/Riyadh", "en");
        // 22:30 UTC Thursday = 01:30 Friday in Riyadh
        var cal = new TenantCalendar(new FixedTenant(tenant), new Clock(new DateTimeOffset(2026, 12, 3, 22, 30, 0, TimeSpan.Zero)), new StubWorkingDayProvider());
        Assert.Equal(new DateOnly(2026, 12, 4), cal.Today);
        Assert.False(cal.IsWorkingDay(new DateOnly(2026, 12, 4))); // Friday
        Assert.Equal(new DateOnly(2026, 12, 6), cal.AddWorkingDays(new DateOnly(2026, 12, 3), 1)); // Thu + 1 → Sun
    }
}
