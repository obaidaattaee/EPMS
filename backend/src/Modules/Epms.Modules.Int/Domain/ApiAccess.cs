using System.Security.Cryptography;
using System.Text;

namespace Epms.Modules.Int.Domain;

/// <summary>
/// The public API scopes (M20 §6.1). A client-credentials token acts with the permission grants of its scopes; a delegated token acts with the
/// user's own permissions. Either way the token reaches only endpoints that declare a scope it holds (SDC-05).
/// </summary>
public static class ApiScopeCatalogue
{
    public sealed record Definition(string Key, string Resource, string Access, IReadOnlyDictionary<string, string> Grants);

    private static Definition D(string key, params (string Permission, string Scope)[] grants)
    {
        var dot = key.LastIndexOf('.');
        return new Definition(key, key[..dot], key[(dot + 1)..], grants.ToDictionary(g => g.Permission, g => g.Scope));
    }

    public static readonly IReadOnlyList<Definition> All =
    [
        D("documents.read", ("doc.view_published", "all")),
        D("documents.write", ("doc.view_published", "all"), ("doc.edit", "all")),
        D("attestations.read", ("att.view_status", "all")),
        D("attestations.write", ("att.view_status", "all"), ("att.manage_campaigns", "all")),
        D("directory.read", ("users.manage", "all")),
        D("directory.write", ("users.manage", "all"), ("users.import", "all")),
        D("exceptions.read", ("exc.view", "all")),
        D("exceptions.write", ("exc.view", "all"), ("exc.request", "all")),
        D("frameworks.read", ("cmp.manage_mapping", "view")),
        D("mappings.read", ("cmp.manage_mapping", "view")),
        D("reports.read", ("rpt.view", "all"), ("rpt.build", "all")),
        D("audit.read", ("audit.view", "all")),
        D("cases.write", ("vio.report", "all")),
    ];

    public static Definition? Find(string key) => All.FirstOrDefault(d => d.Key == key);

    /// <summary>A scope list a client may hold: known keys only, no duplicates, at least one.</summary>
    public static IReadOnlyList<string>? Normalise(IEnumerable<string>? scopes)
    {
        var list = (scopes ?? []).Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        return list.Count == 0 || list.Any(s => Find(s) is null) ? null : list.Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>Grants of a client-credentials token: the union of its scopes' grants.</summary>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> GrantsOf(IEnumerable<string> scopes)
    {
        var result = new Dictionary<string, HashSet<string>>();
        foreach (var d in scopes.Select(Find).OfType<Definition>())
            foreach (var (perm, scope) in d.Grants)
            {
                if (!result.TryGetValue(perm, out var set)) result[perm] = set = [];
                set.Add(scope);
            }
        return result.ToDictionary(kv => kv.Key, kv => (IReadOnlySet<string>)kv.Value);
    }

    /// <summary>A token holding <paramref name="granted"/> may call an endpoint that declares <paramref name="required"/> (any of).</summary>
    public static bool Allows(IReadOnlyCollection<string> granted, IReadOnlyCollection<string> required) =>
        required.Count > 0 && required.Any(granted.Contains);
}

/// <summary>Credentials: random, prefixed (so leaked values are recognisable), stored only as SHA-256.</summary>
public static class Credentials
{
    public const string ClientSecretPrefix = "epcs_", AccessTokenPrefix = "epat_", ScimTokenPrefix = "epscim_", WebhookSecretPrefix = "whsec_",
        ClientIdPrefix = "cl_";

    public static string NewSecret(string prefix, int bytes = 32) =>
        prefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string NewClientId() => ClientIdPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));

    public static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    public static string Last4(string value) => value.Length <= 4 ? value : value[^4..];

    public static bool Matches(string presented, byte[] storedHash) =>
        storedHash.Length == 32 && CryptographicOperations.FixedTimeEquals(Hash(presented), storedHash);

    /// <summary>PKCE S256: BASE64URL(SHA256(verifier)) equals the challenge.</summary>
    public static bool PkceMatches(string verifier, string challenge)
    {
        if (verifier.Length is < 43 or > 128) return false;
        var computed = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(computed), Encoding.ASCII.GetBytes(challenge));
    }
}
