using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Epms.Modules.Int.Contracts;
using Epms.Modules.Int.Domain;
using Novell.Directory.Ldap;

namespace Epms.Modules.Int.Application;

/// <summary>A directory read failure with a safe code (server messages are passed through only when they carry no secrets).</summary>
public sealed class DirectoryException(string code, string? message = null) : Exception(message ?? code)
{
    public string Code { get; } = code;
}

/// <summary>Helpers shared by the HTTP directory connectors (token caching per sync, JSON GETs through the outbound guard).</summary>
internal abstract class HttpDirectoryConnector(IOutboundHttp outbound)
{
    /// <summary>Extra config key the sync engine passes: the groups the rules refer to (comma separated).</summary>
    public const string RuleGroupsKey = "__ruleGroups";

    private readonly Dictionary<string, string> _tokens = new();

    protected async Task<string> TokenAsync(string key, Func<HttpClient, Task<string>> fetch, CancellationToken ct)
    {
        if (_tokens.TryGetValue(key, out var t)) return t;
        using var http = await outbound.ClientAsync(ct, TimeSpan.FromSeconds(30));
        return _tokens[key] = await fetch(http);
    }

    protected async Task<(JsonNode Body, HttpResponseHeaders Headers)> GetAsync(string url, AuthenticationHeaderValue auth, CancellationToken ct)
    {
        using var http = await outbound.ClientAsync(ct, TimeSpan.FromSeconds(30));
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = auth;
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) throw new DirectoryException((int)res.StatusCode is 401 or 403 ? "authentication_failed" : $"http_{(int)res.StatusCode}");
        return (JsonNode.Parse(await res.Content.ReadAsStringAsync(ct)) ?? new JsonObject(), res.Headers);
    }

    protected static async Task<string> PostTokenAsync(HttpClient http, string url, IDictionary<string, string> form, CancellationToken ct)
    {
        using var res = await http.PostAsync(url, new FormUrlEncodedContent(form), ct);
        if (!res.IsSuccessStatusCode) throw new DirectoryException("authentication_failed");
        var body = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct));
        return body?["access_token"]?.GetValue<string>() ?? throw new DirectoryException("authentication_failed");
    }

    protected static string Cfg(DirectoryConnection c, string key) =>
        c.Config.GetValueOrDefault(key) is { Length: > 0 } v ? v : throw new DirectoryException("config_incomplete", key);

    protected static string? CfgOpt(DirectoryConnection c, string key) => c.Config.GetValueOrDefault(key) is { Length: > 0 } v ? v : null;

    protected static string Secret(DirectoryConnection c, string key) =>
        c.Secrets.GetValueOrDefault(key) is { Length: > 0 } v ? v : throw new DirectoryException("secret_missing", key);

    protected static IReadOnlyList<string> RuleGroups(DirectoryConnection c) =>
        (c.Config.GetValueOrDefault(RuleGroupsKey) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Flattens a JSON object into dotted string attributes (arrays: first element; booleans and numbers as text).</summary>
    protected static Dictionary<string, string?> Flatten(JsonObject o, string prefix = "")
    {
        var d = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in o)
        {
            var key = prefix + k;
            switch (v)
            {
                case JsonObject child: foreach (var kv in Flatten(child, key + ".")) d[kv.Key] = kv.Value; break;
                case JsonArray arr when arr.FirstOrDefault() is JsonObject first: foreach (var kv in Flatten(first, key + ".")) d[kv.Key] = kv.Value; break;
                case JsonArray arr: d[key] = arr.FirstOrDefault()?.ToString(); break;
                case JsonValue val: d[key] = val.TryGetValue<string>(out var s) ? s : val.ToJsonString(); break;
                default: d[key] = null; break;
            }
        }
        return d;
    }
}

/// <summary>
/// Microsoft Entra ID through Microsoft Graph (client credentials): users/delta with the deltaLink as the next run's cursor (only changes after
/// the first run), the configured group's transitive members as the scope, and rule groups (object ids) for group → role rules.
/// </summary>
internal sealed class EntraDirectoryConnector(IOutboundHttp outbound) : HttpDirectoryConnector(outbound), IDirectoryConnector
{
    public const string Graph = "https://graph.microsoft.com/v1.0";
    private const string Select = "id,mail,userPrincipalName,displayName,givenName,surname,jobTitle,department,employeeId,accountEnabled";
    private readonly Dictionary<string, HashSet<string>> _members = new();

    public string Kind => DirectoryKinds.Entra;
    public DirectoryCapabilities Capabilities { get; } = new(true, true, false);
    public bool Cloud => true;

    private Task<string> Token(DirectoryConnection c, CancellationToken ct) =>
        TokenAsync("graph", http => PostTokenAsync(http, $"https://login.microsoftonline.com/{Uri.EscapeDataString(Cfg(c, "azureTenantId"))}/oauth2/v2.0/token",
            new Dictionary<string, string>
            {
                ["client_id"] = Cfg(c, "clientId"), ["client_secret"] = Secret(c, "clientSecret"), ["scope"] = "https://graph.microsoft.com/.default",
                ["grant_type"] = "client_credentials",
            }, ct), ct);

    private async Task<AuthenticationHeaderValue> Auth(DirectoryConnection c, CancellationToken ct) => new("Bearer", await Token(c, ct));

    public async Task<DirectoryTestResult> TestConnectionAsync(DirectoryConnection c, CancellationToken ct)
    {
        var auth = await Auth(c, ct);
        if (CfgOpt(c, "groupId") is { } g)
        {
            await GetAsync($"{Graph}/groups/{Uri.EscapeDataString(g)}?$select=id,displayName", auth, ct);
            return new DirectoryTestResult(true, null, null, (await MembersAsync(c, g, ct)).Count);
        }
        var (body, _) = await GetAsync($"{Graph}/users?$top=1&$select=id", auth, ct);
        return new DirectoryTestResult(true, null, null, (body["value"] as JsonArray)?.Count);
    }

    private async Task<HashSet<string>> MembersAsync(DirectoryConnection c, string groupId, CancellationToken ct)
    {
        if (_members.TryGetValue(groupId, out var m)) return m;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? url = $"{Graph}/groups/{Uri.EscapeDataString(groupId)}/transitiveMembers/microsoft.graph.user?$select=id&$top=999";
        var auth = await Auth(c, ct);
        for (var page = 0; url is not null && page < 1000; page++)
        {
            var (body, _) = await GetAsync(url, auth, ct);
            foreach (var u in (body["value"] as JsonArray ?? []).OfType<JsonObject>()) if (u["id"]?.GetValue<string>() is { } id) set.Add(id);
            url = body["@odata.nextLink"]?.GetValue<string>();
        }
        return _members[groupId] = set;
    }

    public async Task<DirectoryPage> ReadUsersAsync(DirectoryConnection c, string? cursor, CancellationToken ct)
    {
        var url = cursor ?? $"{Graph}/users/delta?$select={Select}";
        if (!url.StartsWith(Graph + "/", StringComparison.Ordinal)) throw new DirectoryException("cursor_invalid");
        var (body, _) = await GetAsync(url, await Auth(c, ct), ct);
        var scope = CfgOpt(c, "groupId") is { } g ? await MembersAsync(c, g, ct) : null;
        var ruleGroups = new Dictionary<string, HashSet<string>>();
        foreach (var rg in RuleGroups(c).Where(r => Guid.TryParse(r, out _))) ruleGroups[rg] = await MembersAsync(c, rg, ct);
        var users = new List<DirectoryUser>();
        var removed = new List<string>();
        foreach (var o in (body["value"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var id = o["id"]?.GetValue<string>();
            if (id is null) continue;
            if (o.ContainsKey("@removed") || scope is not null && !scope.Contains(id)) { removed.Add(id); continue; }
            var raw = Flatten(o);
            if (string.IsNullOrEmpty(raw.GetValueOrDefault("mail"))) raw["mail"] = raw.GetValueOrDefault("userPrincipalName");
            var active = !string.Equals(raw.GetValueOrDefault("accountEnabled"), "false", StringComparison.OrdinalIgnoreCase);
            var groups = ruleGroups.Where(kv => kv.Value.Contains(id)).Select(kv => kv.Key).ToList();
            if (DirectoryFields.Map(Kind, id, raw, c.Mapping, active, groups) is { } u) users.Add(u);
        }
        return new DirectoryPage(users, body["@odata.nextLink"]?.GetValue<string>(), body["@odata.deltaLink"]?.GetValue<string>(), removed);
    }

    public async Task<IReadOnlyList<DirectoryGroup>> ReadGroupsAsync(DirectoryConnection c, CancellationToken ct)
    {
        var ids = RuleGroups(c).Where(r => Guid.TryParse(r, out _)).ToList();
        if (CfgOpt(c, "groupId") is { } g) ids.Add(g);
        var list = new List<DirectoryGroup>();
        foreach (var id in ids.Distinct()) list.Add(new DirectoryGroup(id, id, [.. await MembersAsync(c, id, ct)]));
        return list;
    }
}

/// <summary>Okta (API token, SSWS): the configured group's users or all users, Link-header paging; rule groups found by name.</summary>
internal sealed partial class OktaDirectoryConnector(IOutboundHttp outbound) : HttpDirectoryConnector(outbound), IDirectoryConnector
{
    private readonly Dictionary<string, HashSet<string>> _members = new(StringComparer.OrdinalIgnoreCase);

    public string Kind => DirectoryKinds.Okta;
    public DirectoryCapabilities Capabilities { get; } = new(false, true, false);
    public bool Cloud => true;

    [GeneratedRegex("<([^>]+)>;\\s*rel=\"next\"")]
    private static partial Regex NextLink();

    private static string Org(DirectoryConnection c) => Cfg(c, "orgUrl").TrimEnd('/');
    private static AuthenticationHeaderValue Auth(DirectoryConnection c) => new("SSWS", Secret(c, "apiToken"));

    private static string? Next(HttpResponseHeaders h) =>
        h.TryGetValues("Link", out var links) ? links.Select(l => NextLink().Match(l)).FirstOrDefault(m => m.Success)?.Groups[1].Value : null;

    public async Task<DirectoryTestResult> TestConnectionAsync(DirectoryConnection c, CancellationToken ct)
    {
        var (body, _) = await GetAsync(CfgOpt(c, "groupId") is { } g ? $"{Org(c)}/api/v1/groups/{Uri.EscapeDataString(g)}/users?limit=200" : $"{Org(c)}/api/v1/users?limit=1",
            Auth(c), ct);
        return new DirectoryTestResult(true, null, null, (body as JsonArray)?.Count);
    }

    private async Task<HashSet<string>> MembersByNameAsync(DirectoryConnection c, string name, CancellationToken ct)
    {
        if (_members.TryGetValue(name, out var m)) return m;
        var set = new HashSet<string>(StringComparer.Ordinal);
        var (found, _) = await GetAsync($"{Org(c)}/api/v1/groups?q={Uri.EscapeDataString(name)}&limit=10", Auth(c), ct);
        var group = (found as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(gr => string.Equals(gr["profile"]?["name"]?.GetValue<string>(), name, StringComparison.OrdinalIgnoreCase) || gr["id"]?.GetValue<string>() == name);
        string? url = group?["id"]?.GetValue<string>() is { } id ? $"{Org(c)}/api/v1/groups/{Uri.EscapeDataString(id)}/users?limit=200" : null;
        for (var page = 0; url is not null && page < 1000; page++)
        {
            var (body, headers) = await GetAsync(url, Auth(c), ct);
            foreach (var u in (body as JsonArray ?? []).OfType<JsonObject>()) if (u["id"]?.GetValue<string>() is { } uid) set.Add(uid);
            url = Next(headers);
        }
        return _members[name] = set;
    }

    public async Task<DirectoryPage> ReadUsersAsync(DirectoryConnection c, string? cursor, CancellationToken ct)
    {
        var url = cursor ?? (CfgOpt(c, "groupId") is { } g ? $"{Org(c)}/api/v1/groups/{Uri.EscapeDataString(g)}/users?limit=200" : $"{Org(c)}/api/v1/users?limit=200");
        if (!url.StartsWith(Org(c) + "/", StringComparison.OrdinalIgnoreCase)) throw new DirectoryException("cursor_invalid");
        var (body, headers) = await GetAsync(url, Auth(c), ct);
        var rules = new Dictionary<string, HashSet<string>>();
        foreach (var rg in RuleGroups(c)) rules[rg] = await MembersByNameAsync(c, rg, ct);
        var users = new List<DirectoryUser>();
        foreach (var o in (body as JsonArray ?? []).OfType<JsonObject>())
        {
            var id = o["id"]?.GetValue<string>();
            if (id is null || o["profile"] is not JsonObject profile) continue;
            var raw = Flatten(profile);
            if (string.IsNullOrEmpty(raw.GetValueOrDefault("displayName")))
                raw["displayName"] = $"{raw.GetValueOrDefault("firstName")} {raw.GetValueOrDefault("lastName")}".Trim();
            var status = o["status"]?.GetValue<string>() ?? "ACTIVE";
            var active = status is not ("DEPROVISIONED" or "SUSPENDED");
            if (DirectoryFields.Map(Kind, id, raw, c.Mapping, active, rules.Where(kv => kv.Value.Contains(id)).Select(kv => kv.Key).ToList()) is { } u) users.Add(u);
        }
        return new DirectoryPage(users, Next(headers), null, []);
    }

    public async Task<IReadOnlyList<DirectoryGroup>> ReadGroupsAsync(DirectoryConnection c, CancellationToken ct)
    {
        var list = new List<DirectoryGroup>();
        foreach (var rg in RuleGroups(c)) list.Add(new DirectoryGroup(rg, rg, [.. await MembersByNameAsync(c, rg, ct)]));
        return list;
    }
}

/// <summary>
/// Google Workspace Admin SDK (Directory API) with a service account and domain-wide delegation: an RS256 JWT assertion (sub = the admin) is
/// exchanged for a token; users of the domain, scoped to a group's members when a group key is set.
/// </summary>
internal sealed class GoogleDirectoryConnector(IOutboundHttp outbound) : HttpDirectoryConnector(outbound), IDirectoryConnector
{
    public const string Api = "https://admin.googleapis.com/admin/directory/v1";
    private const string Scopes = "https://www.googleapis.com/auth/admin.directory.user.readonly https://www.googleapis.com/auth/admin.directory.group.member.readonly";
    private readonly Dictionary<string, HashSet<string>> _members = new(StringComparer.OrdinalIgnoreCase);

    public string Kind => DirectoryKinds.Google;
    public DirectoryCapabilities Capabilities { get; } = new(false, true, true);
    public bool Cloud => true;

    /// <summary>The signed assertion (RFC 7523) for the service account key JSON.</summary>
    internal static string Assertion(string keyJson, string subject, DateTimeOffset now)
    {
        var key = JsonNode.Parse(keyJson) as JsonObject ?? throw new DirectoryException("service_account_key_invalid");
        var email = key["client_email"]?.GetValue<string>() ?? throw new DirectoryException("service_account_key_invalid");
        var pem = key["private_key"]?.GetValue<string>() ?? throw new DirectoryException("service_account_key_invalid");
        var aud = key["token_uri"]?.GetValue<string>() ?? "https://oauth2.googleapis.com/token";
        static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var header = B64(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT" }));
        var claims = B64(JsonSerializer.SerializeToUtf8Bytes(new
        {
            iss = email, sub = subject, scope = Scopes, aud, iat = now.ToUnixTimeSeconds(), exp = now.AddMinutes(30).ToUnixTimeSeconds(),
        }));
        using var rsa = RSA.Create();
        try { rsa.ImportFromPem(pem); }
        catch (ArgumentException) { throw new DirectoryException("service_account_key_invalid"); }
        var sig = rsa.SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{header}.{claims}.{B64(sig)}";
    }

    private async Task<AuthenticationHeaderValue> Auth(DirectoryConnection c, CancellationToken ct)
    {
        var keyJson = Secret(c, "serviceAccountKey");
        var tokenUri = (JsonNode.Parse(keyJson) as JsonObject)?["token_uri"]?.GetValue<string>() ?? "https://oauth2.googleapis.com/token";
        var token = await TokenAsync("google", http => PostTokenAsync(http, tokenUri, new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer", ["assertion"] = Assertion(keyJson, Cfg(c, "adminEmail"), DateTimeOffset.UtcNow),
        }, ct), ct);
        return new AuthenticationHeaderValue("Bearer", token);
    }

    private async Task<HashSet<string>> MembersAsync(DirectoryConnection c, string groupKey, CancellationToken ct)
    {
        if (_members.TryGetValue(groupKey, out var m)) return m;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? token = null;
        for (var page = 0; page < 1000; page++)
        {
            var (body, _) = await GetAsync($"{Api}/groups/{Uri.EscapeDataString(groupKey)}/members?maxResults=200{(token is null ? "" : $"&pageToken={Uri.EscapeDataString(token)}")}",
                await Auth(c, ct), ct);
            foreach (var mem in (body["members"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (mem["id"]?.GetValue<string>() is { } id) set.Add(id);
                if (mem["email"]?.GetValue<string>() is { } e) set.Add(e);
            }
            token = body["nextPageToken"]?.GetValue<string>();
            if (token is null) break;
        }
        return _members[groupKey] = set;
    }

    public async Task<DirectoryTestResult> TestConnectionAsync(DirectoryConnection c, CancellationToken ct)
    {
        var (body, _) = await GetAsync($"{Api}/users?domain={Uri.EscapeDataString(Cfg(c, "domain"))}&maxResults=1", await Auth(c, ct), ct);
        return new DirectoryTestResult(true, null, null, (body["users"] as JsonArray)?.Count);
    }

    public async Task<DirectoryPage> ReadUsersAsync(DirectoryConnection c, string? cursor, CancellationToken ct)
    {
        var (body, _) = await GetAsync($"{Api}/users?domain={Uri.EscapeDataString(Cfg(c, "domain"))}&maxResults=500&projection=full" +
                                       (cursor is null ? "" : $"&pageToken={Uri.EscapeDataString(cursor)}"), await Auth(c, ct), ct);
        var scope = CfgOpt(c, "groupKey") is { } g ? await MembersAsync(c, g, ct) : null;
        var rules = new Dictionary<string, HashSet<string>>();
        foreach (var rg in RuleGroups(c)) rules[rg] = await MembersAsync(c, rg, ct);
        var users = new List<DirectoryUser>();
        foreach (var o in (body["users"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var id = o["id"]?.GetValue<string>();
            var email = o["primaryEmail"]?.GetValue<string>();
            if (id is null || scope is not null && !scope.Contains(id) && (email is null || !scope.Contains(email))) continue;
            var raw = Flatten(o);
            if (o["externalIds"] is JsonArray ext && ext.OfType<JsonObject>().FirstOrDefault(x => x["type"]?.GetValue<string>() == "organization") is { } org)
                raw["externalIds.organization"] = org["value"]?.GetValue<string>();
            var active = o["suspended"]?.GetValue<bool>() != true;
            var groups = rules.Where(kv => kv.Value.Contains(id) || email is not null && kv.Value.Contains(email)).Select(kv => kv.Key).ToList();
            if (DirectoryFields.Map(Kind, id, raw, c.Mapping, active, groups) is { } u) users.Add(u);
        }
        return new DirectoryPage(users, body["nextPageToken"]?.GetValue<string>(), null, []);
    }

    public async Task<IReadOnlyList<DirectoryGroup>> ReadGroupsAsync(DirectoryConnection c, CancellationToken ct)
    {
        var list = new List<DirectoryGroup>();
        foreach (var rg in RuleGroups(c)) list.Add(new DirectoryGroup(rg, rg, [.. await MembersAsync(c, rg, ct)]));
        return list;
    }
}

/// <summary>An LDAP entry: its DN and attribute values.</summary>
public sealed record LdapRecord(string Dn, IReadOnlyDictionary<string, string[]> Attributes)
{
    public string? First(string name) => Attributes.FirstOrDefault(kv => kv.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value?.FirstOrDefault();
    public IReadOnlyList<string> All(string name) => Attributes.FirstOrDefault(kv => kv.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value ?? [];
}

public sealed record LdapSettings(string Host, int Port, bool Ldaps, string BindDn, string BindPassword);

/// <summary>The LDAP wire (bind + paged subtree search). Replaceable in tests.</summary>
public interface ILdapSearcher
{
    Task<IReadOnlyList<LdapRecord>> SearchAsync(LdapSettings settings, string baseDn, string filter, string[] attributes, CancellationToken ct);
}

/// <summary>Novell LDAP client: LDAPS (or plain LDAP on-prem), simple bind, paged results (500 per page). The password is never logged.</summary>
internal sealed class NovellLdapSearcher : ILdapSearcher
{
    public async Task<IReadOnlyList<LdapRecord>> SearchAsync(LdapSettings s, string baseDn, string filter, string[] attributes, CancellationToken ct)
    {
        var options = new LdapConnectionOptions();
        if (s.Ldaps) options = options.UseSsl();
        using var conn = new LdapConnection(options) { ConnectionTimeout = 15_000 };
        try
        {
            await conn.ConnectAsync(s.Host, s.Port, ct);
            await conn.BindAsync(s.BindDn, s.BindPassword, ct);
            var entries = await conn.SearchUsingSimplePagingAsync(new SearchOptions(baseDn, LdapConnection.ScopeSub, filter, attributes), 500, ct);
            return entries.Select(e =>
            {
                var attrs = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
                foreach (var a in e.GetAttributeSet()) attrs[a.Name] = a.StringValueArray;
                return new LdapRecord(e.Dn, attrs);
            }).ToList();
        }
        catch (LdapException e) when (e.ResultCode == LdapException.InvalidCredentials) { throw new DirectoryException("authentication_failed"); }
        catch (LdapException e) { throw new DirectoryException("ldap_error", e.LdapErrorMessage is { Length: > 0 and < 200 } m ? m : e.ResultCode.ToString()); }
    }
}

/// <summary>
/// LDAP / Active Directory: users under the base DN matching the user filter (a full read each run), groups from memberOf and the group
/// filter. Disabled AD accounts (userAccountControl bit 2) count as inactive. LDAP goes direct (not through the HTTP proxy) but the host still
/// passes the SSRF / allow-list rules.
/// </summary>
internal sealed class LdapDirectoryConnector(ILdapSearcher ldap, IOutboundHttp outbound) : IDirectoryConnector
{
    public string Kind => DirectoryKinds.Ldap;
    public DirectoryCapabilities Capabilities { get; } = new(false, true, false);
    public bool Cloud => false;

    private async Task<LdapSettings> SettingsAsync(DirectoryConnection c, CancellationToken ct)
    {
        var host = c.Config.GetValueOrDefault("host") ?? throw new DirectoryException("config_incomplete", "host");
        if (await outbound.CheckUrlAsync($"https://{host}/", ct) is { } blocked) throw new DirectoryException(blocked);
        var ldaps = !string.Equals(c.Config.GetValueOrDefault("ldaps"), "false", StringComparison.OrdinalIgnoreCase);
        var port = int.TryParse(c.Config.GetValueOrDefault("port"), out var p) ? p : ldaps ? 636 : 389;
        return new LdapSettings(host, port, ldaps, c.Config.GetValueOrDefault("bindDn") ?? "", c.Secrets.GetValueOrDefault("bindPassword") ?? "");
    }

    private static string BaseDn(DirectoryConnection c) => c.Config.GetValueOrDefault("baseDn") is { Length: > 0 } b ? b : throw new DirectoryException("config_incomplete", "baseDn");
    private static string UserFilter(DirectoryConnection c) => c.Config.GetValueOrDefault("userFilter") is { Length: > 0 } f ? f : "(|(objectClass=inetOrgPerson)(objectClass=user))";
    private static string GroupFilter(DirectoryConnection c) => c.Config.GetValueOrDefault("groupFilter") is { Length: > 0 } f ? f : "(|(objectClass=groupOfNames)(objectClass=group))";

    public async Task<DirectoryTestResult> TestConnectionAsync(DirectoryConnection c, CancellationToken ct)
    {
        var users = await ldap.SearchAsync(await SettingsAsync(c, ct), BaseDn(c), UserFilter(c), ["mail"], ct);
        return new DirectoryTestResult(true, null, null, users.Count);
    }

    public async Task<DirectoryPage> ReadUsersAsync(DirectoryConnection c, string? cursor, CancellationToken ct)
    {
        var defaults = DirectoryFields.Defaults(Kind);
        var attrs = DirectoryFields.All.Select(f => c.Mapping.TryGetValue(f, out var m) && m.Length > 0 ? m : defaults.GetValueOrDefault(f)).OfType<string>()
            .Concat(["memberOf", "entryUUID", "objectGUID", "userAccountControl"]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var records = await ldap.SearchAsync(await SettingsAsync(c, ct), BaseDn(c), UserFilter(c), attrs, ct);
        return new DirectoryPage(ToUsers(records, c.Mapping), null, null, []);
    }

    internal static IReadOnlyList<DirectoryUser> ToUsers(IReadOnlyList<LdapRecord> records, IReadOnlyDictionary<string, string> mapping)
    {
        var users = new List<DirectoryUser>();
        foreach (var r in records)
        {
            var raw = r.Attributes.ToDictionary(kv => kv.Key, kv => (string?)kv.Value.FirstOrDefault(), StringComparer.OrdinalIgnoreCase);
            raw["dn"] = r.Dn;
            var disabled = int.TryParse(r.First("userAccountControl"), out var uac) && (uac & 2) != 0;
            var id = r.First("entryUUID") ?? r.First("objectGUID") ?? r.Dn;
            if (DirectoryFields.Map(DirectoryKinds.Ldap, id, raw, mapping, !disabled, r.All("memberOf")) is { } u) users.Add(u);
        }
        return users;
    }

    public async Task<IReadOnlyList<DirectoryGroup>> ReadGroupsAsync(DirectoryConnection c, CancellationToken ct)
    {
        var records = await ldap.SearchAsync(await SettingsAsync(c, ct), BaseDn(c), GroupFilter(c), ["cn", "member", "uniqueMember"], ct);
        return records.Select(r => new DirectoryGroup(r.Dn, r.First("cn") ?? r.Dn, [.. r.All("member").Concat(r.All("uniqueMember"))])).ToList();
    }
}
