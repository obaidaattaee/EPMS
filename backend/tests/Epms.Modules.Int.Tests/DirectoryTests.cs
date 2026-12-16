using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Epms.Modules.Int.Application;
using Epms.Modules.Int.Contracts;
using Epms.Modules.Int.Domain;

namespace Epms.Modules.Int.Tests;

/// <summary>
/// Directory connectors against recorded / mocked APIs: Entra ID delta (first run full, then changes only; removal from the scoped group),
/// Okta Link paging, Google service-account assertion and group scope, LDAP attribute and group mapping, and the shared sync planner.
/// </summary>
public sealed class DirectoryTests
{
    /// <summary>An outbound stand-in answering each request from a route table (path+query contains → JSON), recording the URLs.</summary>
    private sealed class Routes : IOutboundHttp
    {
        public List<(string Url, string? Auth)> Calls { get; } = [];
        public List<(string Contains, Func<HttpResponseMessage>)> Table { get; } = [];

        public void On(string contains, string json, IDictionary<string, string>? headers = null) => Table.Insert(0, (contains, () =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            foreach (var (k, v) in headers ?? new Dictionary<string, string>()) r.Headers.TryAddWithoutValidation(k, v);
            return r;
        }));

        public Task<OutboundPolicy> PolicyAsync(CancellationToken ct) => Task.FromResult(OutboundPolicy.SaaS);
        public Task<string?> CheckUrlAsync(string? url, CancellationToken ct) => Task.FromResult<string?>(null);
        public Task<System.Net.IPAddress> ResolveVettedAsync(string? host, CancellationToken ct) => Task.FromResult(System.Net.IPAddress.Parse("93.184.216.34"));

        public Task<HttpClient> ClientAsync(CancellationToken ct, TimeSpan? timeout = null) => Task.FromResult(new HttpClient(new Handler(this)));

        private sealed class Handler(Routes owner) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                var url = Uri.UnescapeDataString(request.RequestUri!.ToString());
                owner.Calls.Add((url, request.Headers.Authorization?.ToString()));
                var hit = owner.Table.FirstOrDefault(t => url.Contains(t.Contains, StringComparison.Ordinal));
                return Task.FromResult(hit.Item2?.Invoke() ?? new HttpResponseMessage(HttpStatusCode.NotFound));
            }
        }
    }

    private static DirectoryConnection Conn(Dictionary<string, string?> config, Dictionary<string, string> secrets) =>
        new(config, secrets, new Dictionary<string, string>());

    private static async Task<(List<DirectoryUser> Users, List<string> Removed, string? Delta)> ReadAll(IDirectoryConnector c, DirectoryConnection conn, string? cursor)
    {
        var users = new List<DirectoryUser>();
        var removed = new List<string>();
        string? delta = null;
        for (var i = 0; i < 20; i++)
        {
            var p = await c.ReadUsersAsync(conn, cursor, default);
            users.AddRange(p.Users);
            removed.AddRange(p.Removed);
            delta = p.DeltaCursor ?? delta;
            if (p.NextCursor is null) break;
            cursor = p.NextCursor;
        }
        return (users, removed, delta);
    }

    private static string GraphUser(string id, string mail, string name, string title = "Analyst", bool enabled = true) =>
        $$"""{"id":"{{id}}","mail":"{{mail}}","displayName":"{{name}}","jobTitle":"{{title}}","department":"FIN","employeeId":"E-{{id}}","accountEnabled":{{(enabled ? "true" : "false")}}}""";

    [Fact]
    public async Task Entra_delta_fetches_everything_once_then_only_changes_and_removal_from_scope_deactivates_when_on()
    {
        var api = new Routes();
        api.On("login.microsoftonline.com/tid/oauth2/v2.0/token", """{"access_token":"graph-token","expires_in":3599}""");
        api.On("/groups/scope-g/transitiveMembers", """{"value":[{"id":"u1"},{"id":"u2"}]}""");
        api.On("/groups/11111111-1111-1111-1111-111111111111/transitiveMembers", """{"value":[{"id":"u1"}]}""");
        api.On("/users/delta?$select=", $$"""{"value":[{{GraphUser("u1", "aya@nour.sa", "Aya")}}],"@odata.nextLink":"https://graph.microsoft.com/v1.0/users/delta?$skiptoken=p2"}""");
        api.On("/users/delta?$skiptoken=p2", $$"""{"value":[{{GraphUser("u2", "badr@nour.sa", "Badr")}},{{GraphUser("u9", "out@nour.sa", "Out of scope")}}],"@odata.deltaLink":"https://graph.microsoft.com/v1.0/users/delta?$deltatoken=d1"}""");
        var conn = Conn(new() { ["azureTenantId"] = "tid", ["clientId"] = "cid", ["groupId"] = "scope-g", [HttpDirectoryConnector.RuleGroupsKey] = "11111111-1111-1111-1111-111111111111" },
            new() { ["clientSecret"] = "s3cret" });

        var first = await ReadAll(new EntraDirectoryConnector(api), conn, null);
        Assert.Equal(["aya@nour.sa", "badr@nour.sa"], first.Users.Select(u => u.Email));
        Assert.Equal(["u9"], first.Removed); // outside the scoped group
        Assert.Equal("https://graph.microsoft.com/v1.0/users/delta?$deltatoken=d1", first.Delta);
        Assert.Equal(["11111111-1111-1111-1111-111111111111"], first.Users.Single(u => u.ExternalId == "u1").Groups);
        Assert.All(api.Calls.Where(c => c.Url.Contains("graph.microsoft.com")), c => Assert.Equal("Bearer graph-token", c.Auth));
        Assert.DoesNotContain(api.Calls, c => c.Url.Contains("s3cret"));

        var rules = new DirectoryRules([new GroupRoleRule("11111111-1111-1111-1111-111111111111", "approver_key")], [], null, true, null);
        var plan1 = DirectoryPlanner.Plan([], first.Users, first.Removed, true, rules, _ => false);
        Assert.Equal(2, plan1.Creates);
        Assert.Equal(["approver_key"], plan1.Users.Single(p => p.User.ExternalId == "u1").RoleKeys);
        var known = plan1.Users.Select(p => new KnownMember(p.User.ExternalId, Guid.NewGuid(), p.User.Email, p.Hash, true)).ToList();

        // Second run: the delta link returns only Aya's new title; Badr was taken out of the scoped group.
        var api2 = new Routes();
        api2.On("oauth2/v2.0/token", """{"access_token":"graph-token"}""");
        api2.On("/groups/scope-g/transitiveMembers", """{"value":[{"id":"u1"}]}""");
        api2.On("/groups/11111111-1111-1111-1111-111111111111/transitiveMembers", """{"value":[{"id":"u1"}]}""");
        api2.On("$deltatoken=d1", $$"""{"value":[{{GraphUser("u1", "aya@nour.sa", "Aya", "Senior analyst")}}],"@odata.deltaLink":"https://graph.microsoft.com/v1.0/users/delta?$deltatoken=d2"}""");
        var entra2 = new EntraDirectoryConnector(api2);
        var second = await ReadAll(entra2, conn, first.Delta);
        Assert.DoesNotContain(api2.Calls, c => c.Url.Contains("$select=id,mail"));
        Assert.Equal(["aya@nour.sa"], second.Users.Select(u => u.Email));
        Assert.Equal("Senior analyst", second.Users[0].JobTitleEn);
        // The engine compares the scope group with the members seen in scope (delta reads don't list unchanged people).
        var scope = (await entra2.ReadGroupsAsync(conn, default)).Single(g => g.ExternalId == "scope-g").MemberExternalIds;
        var removed = known.Where(k => !scope.Contains(k.ExternalId)).Select(k => k.ExternalId).ToList();
        Assert.Equal(["u2"], removed);
        var plan2 = DirectoryPlanner.Plan(known, second.Users, removed, false, rules, _ => true);
        Assert.Equal(1, plan2.Updates);
        Assert.Equal("badr@nour.sa", Assert.Single(plan2.Removed).Email);
        // Unchanged people are not touched; with the switch off the removed person is only marked out of scope by the engine.
        var unchanged = DirectoryPlanner.Plan(known, first.Users, [], false, rules, _ => true);
        Assert.All(unchanged.Users, p => Assert.Equal("unchanged", p.Action));
        Assert.Empty(unchanged.Removed);
    }

    [Fact]
    public async Task Okta_pages_with_the_link_header_and_reads_profiles()
    {
        var api = new Routes();
        api.On("/api/v1/groups/00g1/users?limit=200", """[{"id":"00u1","status":"ACTIVE","profile":{"email":"aya@nour.sa","firstName":"Aya","lastName":"One","title":"Analyst"}}]""",
            new Dictionary<string, string> { ["Link"] = "<https://nour.okta.com/api/v1/groups/00g1/users?after=00u1&limit=200>; rel=\"next\"" });
        api.On("after=00u1", """[{"id":"00u2","status":"SUSPENDED","profile":{"email":"badr@nour.sa","displayName":"Badr Two"}}]""");
        var conn = Conn(new() { ["orgUrl"] = "https://nour.okta.com", ["groupId"] = "00g1" }, new() { ["apiToken"] = "ssws-token" });
        var okta = new OktaDirectoryConnector(api);
        var all = await ReadAll(okta, conn, null);
        Assert.Equal(2, all.Users.Count);
        Assert.Equal("Aya One", all.Users[0].NameEn);
        Assert.False(all.Users[1].Active);
        Assert.All(api.Calls, c => Assert.Equal("SSWS ssws-token", c.Auth));
        await Assert.ThrowsAsync<DirectoryException>(() => okta.ReadUsersAsync(conn, "https://evil.example/api/v1/users", default));
    }

    [Fact]
    public async Task Google_signs_a_service_account_assertion_and_scopes_to_the_group()
    {
        using var rsa = RSA.Create(2048);
        var key = new JsonObject
        {
            ["client_email"] = "sync@nour-project.iam.gserviceaccount.com", ["private_key"] = rsa.ExportPkcs8PrivateKeyPem(), ["token_uri"] = "https://oauth2.googleapis.com/token",
        }.ToJsonString();
        var jwt = GoogleDirectoryConnector.Assertion(key, "admin@nour.sa", DateTimeOffset.UtcNow);
        var parts = jwt.Split('.');
        static byte[] B64(string s) => Convert.FromBase64String(s.Replace('-', '+').Replace('_', '/').PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
        Assert.True(rsa.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), B64(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        var claims = JsonNode.Parse(B64(parts[1]))!;
        Assert.Equal("admin@nour.sa", claims["sub"]!.GetValue<string>());
        Assert.Equal("https://oauth2.googleapis.com/token", claims["aud"]!.GetValue<string>());
        Assert.Throws<DirectoryException>(() => GoogleDirectoryConnector.Assertion("{}", "a", DateTimeOffset.UtcNow));

        var api = new Routes();
        api.On("oauth2.googleapis.com/token", """{"access_token":"g-token"}""");
        api.On("/groups/staff@nour.sa/members", """{"members":[{"id":"1","email":"aya@nour.sa"}]}""");
        api.On("/users?domain=nour.sa", """
            {"users":[{"id":"1","primaryEmail":"aya@nour.sa","name":{"fullName":"Aya One"},"orgUnitPath":"/FIN","organizations":[{"title":"Analyst"}],
              "externalIds":[{"type":"organization","value":"E-1"}],"suspended":false},
              {"id":"2","primaryEmail":"zed@nour.sa","name":{"fullName":"Zed"},"suspended":false}]}
            """);
        var conn = Conn(new() { ["adminEmail"] = "admin@nour.sa", ["domain"] = "nour.sa", ["groupKey"] = "staff@nour.sa" }, new() { ["serviceAccountKey"] = key });
        var page = await new GoogleDirectoryConnector(api).ReadUsersAsync(conn, null, default);
        var u = Assert.Single(page.Users);
        Assert.Equal(("aya@nour.sa", "Aya One", "E-1", "Analyst"), (u.Email, u.NameEn, u.EmployeeNo, u.JobTitleEn));
        Assert.Contains(api.Calls, c => c.Auth == "Bearer g-token");
    }

    [Fact]
    public void Ldap_entries_map_attributes_groups_and_disabled_accounts()
    {
        var records = new List<LdapRecord>
        {
            new("uid=aya,ou=people,dc=nour,dc=sa", new Dictionary<string, string[]>
            {
                ["mail"] = ["Aya@Nour.SA"], ["cn"] = ["Aya One"], ["title"] = ["Analyst"], ["entryUUID"] = ["e-1"],
                ["memberOf"] = ["cn=finance-managers,ou=groups,dc=nour,dc=sa"],
            }),
            new("cn=Badr,ou=people,dc=nour,dc=sa", new Dictionary<string, string[]>
            {
                ["mail"] = ["badr@nour.sa"], ["cn"] = ["Badr"], ["userAccountControl"] = ["514"],
            }),
            new("cn=nomail,ou=people,dc=nour,dc=sa", new Dictionary<string, string[]> { ["cn"] = ["No mail"] }),
        };
        var users = LdapDirectoryConnector.ToUsers(records, new Dictionary<string, string>());
        Assert.Equal(2, users.Count);
        Assert.Equal(("e-1", "aya@nour.sa", "Aya One", true), (users[0].ExternalId, users[0].Email, users[0].NameEn, users[0].Active));
        Assert.Equal("cn=Badr,ou=people,dc=nour,dc=sa", users[1].ExternalId);
        Assert.False(users[1].Active);

        var rules = new DirectoryRules([new GroupRoleRule("finance-managers", "lm_key"), new GroupRoleRule("cn=auditors", "aud_key")], [], null, false, null);
        Assert.Equal(["lm_key"], rules.RolesFor(users[0]));
        Assert.Empty(rules.RolesFor(users[1]));
        Assert.True(DirectoryRules.GroupMatches("cn=finance-managers", "CN=Finance-Managers,OU=Groups,DC=nour"));

        // A custom mapping wins over the defaults.
        var mapped = LdapDirectoryConnector.ToUsers(records.Take(1).ToList(), new Dictionary<string, string> { [DirectoryFields.NameEn] = "title" });
        Assert.Equal("Analyst", mapped[0].NameEn);
    }

    [Fact]
    public void Planner_counts_creates_updates_and_removals_for_a_full_read()
    {
        DirectoryUser U(string id, string email, bool active = true) =>
            new(id, email, id, null, null, null, null, null, null, active, [], new Dictionary<string, string?>());
        var rules = DirectoryRules.Empty with { DeactivateOnRemoval = true };
        var users = new List<DirectoryUser> { U("a", "a@x.sa"), U("b", "b@x.sa"), U("c", "c@x.sa", active: false) };
        var known = new List<KnownMember>
        {
            new("b", Guid.NewGuid(), "b@x.sa", [1], true),
            new("c", Guid.NewGuid(), "c@x.sa", DirectoryPlanner.Hash(users[2], []), true),
            new("gone", Guid.NewGuid(), "gone@x.sa", [1], true),
            new("old", Guid.NewGuid(), "old@x.sa", [1], false),
        };
        var plan = DirectoryPlanner.Plan(known, users, [], true, rules, e => e == "a@x.sa");
        Assert.Equal(0, plan.Creates);
        Assert.Equal(2, plan.Updates); // a links to an existing person, b changed
        Assert.Equal(["c@x.sa", "gone@x.sa"], plan.Removed.Select(r => r.Email).Order());
        Assert.Equal(1, DirectoryPlanner.Plan([], [U("n", "n@x.sa")], [], true, rules, _ => false).Creates);
        Assert.True(new DirectorySchedule("daily", "06:00").IsDue(new DateTime(2026, 12, 15, 6, 1, 0), new DateTime(2026, 12, 16, 6, 5, 0)));
        Assert.False(new DirectorySchedule("daily", "06:00").IsDue(new DateTime(2026, 12, 16, 6, 1, 0), new DateTime(2026, 12, 16, 9, 0, 0)));
        Assert.True(new DirectorySchedule("hourly", null).IsDue(null, DateTime.Now));
        Assert.False(new DirectorySchedule("manual", null).IsDue(null, DateTime.Now));
        Assert.False(new DirectorySchedule("daily", "25:00").IsValid);
    }
}
