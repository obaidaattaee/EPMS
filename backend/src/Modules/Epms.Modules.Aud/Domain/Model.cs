using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;

namespace Epms.Modules.Aud.Domain;

// ── Entities (schema aud) ───────────────────────────────────────────────────────────────────────────────────────────

public sealed class ChainStatus : ITenantOwned
{
    public Guid TenantId { get; set; }
    public long VerifiedThroughSeq { get; set; }
    public byte[]? VerifiedThroughHash { get; set; }
    public DateTimeOffset? LastVerifiedAt { get; set; }
    public DateTimeOffset? LastFullAt { get; set; }
    public bool Ok { get; set; } = true;
    public long? FirstBrokenSeq { get; set; }
    public DateTimeOffset? BrokenAt { get; set; }
    public long EventCount { get; set; }
}

public sealed class AnchorRow : ITenantOwned
{
    public Guid TenantId { get; set; }
    public DateOnly Date { get; set; }
    public long HeadSeq { get; set; }
    public byte[]? HeadHash { get; set; }
    public byte[]? PrevAnchorHash { get; set; }
    public byte[] AnchorHash { get; set; } = [];
    public string ObjectKey { get; set; } = "";
    public DateTimeOffset ObjectLockUntil { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ExportLog : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Kind { get; set; } = "";
    public string Params { get; set; } = "{}";
    public Guid RequestedBy { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public string Status { get; set; } = "queued";
    public Guid[] FileIds { get; set; } = [];
    public string[] FileNames { get; set; } = [];
    public long SizeBytes { get; set; }
    public string? Sha256 { get; set; }
    public string? SignatureRef { get; set; }
    public long? RowCount { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class EvidencePack : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Name { get; set; } = "";
    public string ScopeType { get; set; } = "";
    public string[] ScopeRefs { get; set; } = [];
    public DateOnly PeriodFrom { get; set; }
    public DateOnly PeriodTo { get; set; }
    public string[] Contents { get; set; } = [];
    public string Language { get; set; } = "en";
    public string? Preset { get; set; }
    public string Status { get; set; } = "queued";
    public int Progress { get; set; }
    public string? Error { get; set; }
    public Guid? PdfFileId { get; set; }
    public Guid? ZipFileId { get; set; }
    public string? PdfSha256 { get; set; }
    public string? ZipSha256 { get; set; }
    public string? ManifestSha256 { get; set; }
    public long SizeBytes { get; set; }
    public long? ChainHeadSeq { get; set; }
    public Guid RequestedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class ElevatedAccess : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid GranteeId { get; set; }
    public string ClassificationCeiling { get; set; } = "restricted";
    public string[] OrgUnits { get; set; } = [];
    public Guid[] DocumentIds { get; set; } = [];
    public Guid[] Frameworks { get; set; } = [];
    public string Reason { get; set; } = "";
    public Guid RequestedBy { get; set; }
    public Guid? ApproverId { get; set; }
    public string Status { get; set; } = ElevatedStatus.Pending;
    public int DurationDays { get; set; }
    public DateTimeOffset? StartsAt { get; set; }
    public DateTimeOffset? EndsAt { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? DecisionNote { get; set; }
}

public sealed class SavedAuditView : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OwnerId { get; set; }
    public string Name { get; set; } = "";
    public string Filters { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class AudSettings : ITenantOwned
{
    public Guid TenantId { get; set; }
    public int RetentionYears { get; set; } = 7;
    public int ElevatedMaxDays { get; set; } = 30;
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class SigningKeyRow : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public byte[] Certificate { get; set; } = [];
    public byte[] WrappedKey { get; set; } = [];
    public Guid DekRef { get; set; }
    public string Fingerprint { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RetiredAt { get; set; }
}

public static class ElevatedStatus
{
    public const string Pending = "pending", Approved = "approved", Rejected = "rejected", Active = "active", Expired = "expired", Revoked = "revoked";
}

// ── Pure rules (unit-tested) ────────────────────────────────────────────────────────────────────────────────────────

/// <summary>Action families of the audit explorer (chips, Tenant Admin scope, filter presets).</summary>
public static class ActionFamily
{
    /// <summary>The families a Tenant Admin (audit.view scope config_events) sees (SRS §10, SDC-05).</summary>
    public static readonly string[] ConfigFamilies = ["config", "role", "user", "sso", "integration", "operator", "security"];

    private static readonly (string Prefix, string Family)[] Map =
    [
        ("config.", "config"), ("adm.", "config"), ("kernel.flag.", "config"), ("ntf.template.", "config"), ("ntf.sender_domain.", "config"),
        ("role.", "role"), ("iam.role.", "role"),
        ("user.", "user"), ("iam.user.", "user"),
        ("sso.", "sso"), ("iam.idp.", "sso"), ("iam.sso.", "sso"),
        ("integration.", "integration"),
        ("operator.", "operator"),
        ("security.", "security"), ("iam.security_policy.", "security"), ("iam.sod_policy.", "security"), ("iam.session.", "security"),
        ("legacy.", "legacy"),
        ("audit.", "audit"), ("auditor.", "audit"), ("elevated.", "audit"),
        ("export.", "export"),
        ("case.", "case"),
        ("att.", "attestation"), ("attestation.", "attestation"),
        ("wf.", "workflow"), ("workflow.", "workflow"),
        ("lib.", "document"), ("document.", "document"), ("ver.", "document"), ("pub.", "document"), ("aut.", "document"), ("loc.", "document"),
    ];

    public static string Of(string action)
    {
        foreach (var (prefix, family) in Map)
            if (action.StartsWith(prefix, StringComparison.Ordinal)) return family;
        return "other";
    }

    /// <summary>The action prefixes that make up the given families (SQL LIKE filters).</summary>
    public static IReadOnlyList<string> PrefixesOf(IEnumerable<string> families)
    {
        var set = families.ToHashSet(StringComparer.Ordinal);
        return Map.Where(m => set.Contains(m.Family)).Select(m => m.Prefix).ToList();
    }

    /// <summary>Reads of the audit log itself (hidden unless "Include audit-access events" is on).</summary>
    public static readonly string[] AuditReadActions = ["audit.viewed", "audit.event_viewed"];
}

/// <summary>Which events a caller may see in the explorer (SDC-05, M18 §5 "Audit visibility rules").</summary>
public sealed record AuditVisibility(bool Allowed, bool All, IReadOnlyList<string> Prefixes, bool IncludeOperatorActor, bool ShowCases)
{
    public static readonly AuditVisibility None = new(false, false, [], false, false);

    /// <param name="viewScopes">The caller's scopes of audit.view.</param>
    /// <param name="hasCasesGrant">audit.cases (default off): violation-case events are hidden from everyone else.</param>
    public static AuditVisibility For(IReadOnlySet<string> viewScopes, bool hasCasesGrant)
    {
        if (viewScopes.Contains("all")) return new(true, true, [], true, hasCasesGrant);
        if (viewScopes.Contains("config_events")) return new(true, false, ActionFamily.PrefixesOf(ActionFamily.ConfigFamilies), true, false);
        return None;
    }

    /// <summary>The same rule in memory (detail reads, tests).</summary>
    public bool Permits(string action, string actorType, string objectType)
    {
        if (!Allowed) return false;
        if (CaseEvents.Is(action, objectType)) return ShowCases;
        if (All) return true;
        return Prefixes.Any(p => action.StartsWith(p, StringComparison.Ordinal)) || (IncludeOperatorActor && actorType == "operator");
    }
}

/// <summary>
/// Violation-case events (M16, hidden without audit.cases), in their live and imported (<c>legacy.</c>) forms. One rule for the SQL filter,
/// the in-memory check and the legacy importer.
/// </summary>
public static class CaseEvents
{
    public const string LegacyPrefix = "legacy.";

    private static string Strip(string s) => s.StartsWith(LegacyPrefix, StringComparison.OrdinalIgnoreCase) ? s[LegacyPrefix.Length..] : s;

    public static bool Is(string action, string objectType)
    {
        var a = Strip(action);
        var o = Strip(objectType);
        return o.Equals("violation_case", StringComparison.OrdinalIgnoreCase) || o.StartsWith("violation", StringComparison.OrdinalIgnoreCase)
            || o.Equals("case", StringComparison.OrdinalIgnoreCase) || a.StartsWith("case.", StringComparison.OrdinalIgnoreCase)
            || a.StartsWith("violation.", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The same rule as SQL (columns action, object_type), for WHERE NOT (...).</summary>
    public const string Sql = "(lower(regexp_replace(object_type, '^legacy\\.', '', 'i')) LIKE 'violation%' OR lower(regexp_replace(object_type, '^legacy\\.', '', 'i')) = 'case'"
        + " OR lower(regexp_replace(action, '^legacy\\.', '', 'i')) LIKE 'case.%' OR lower(regexp_replace(action, '^legacy\\.', '', 'i')) LIKE 'violation.%')";
}

/// <summary>Keyset cursor over (at desc, seq desc).</summary>
public static class AuditCursor
{
    public static string Encode(DateTimeOffset at, long seq) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{at.UtcTicks}:{seq}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static (DateTimeOffset At, long Seq)? Decode(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor) || cursor.Length > 64) return null;
        try
        {
            var s = cursor.Replace('-', '+').Replace('_', '/');
            s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(s)).Split(':');
            return parts.Length == 2 && long.TryParse(parts[0], out var ticks) && long.TryParse(parts[1], out var seq) && ticks > 0
                ? (new DateTimeOffset(ticks, TimeSpan.Zero), seq) : null;
        }
        catch (FormatException) { return null; }
    }
}

public static class Hex
{
    public static string Of(byte[]? b) => b is null ? "" : Convert.ToHexStringLower(b);
    public static string Sha256(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));
}

/// <summary>"Chrome 131 · Windows" from a user agent (drawer facts). Unknown parts are left out.</summary>
public static partial class UserAgentSummary
{
    public static string? Of(string? ua)
    {
        if (string.IsNullOrWhiteSpace(ua)) return null;
        string? browser = null;
        foreach (var (re, name) in Browsers)
        {
            var m = re.Match(ua);
            if (m.Success) { browser = $"{name} {m.Groups[1].Value}"; break; }
        }
        var os = ua.Contains("Windows", StringComparison.Ordinal) ? "Windows" : ua.Contains("iPhone", StringComparison.Ordinal) || ua.Contains("iPad", StringComparison.Ordinal) ? "iOS"
            : ua.Contains("Mac OS X", StringComparison.Ordinal) ? "macOS" : ua.Contains("Android", StringComparison.Ordinal) ? "Android"
            : ua.Contains("Linux", StringComparison.Ordinal) ? "Linux" : null;
        var parts = new[] { browser, os }.Where(p => p is not null).ToList();
        return parts.Count == 0 ? (ua.Length > 60 ? ua[..60] : ua) : string.Join(" · ", parts);
    }

    private static readonly (Regex, string)[] Browsers =
    [
        (EdgeRe(), "Edge"), (FirefoxRe(), "Firefox"), (ChromeRe(), "Chrome"), (SafariRe(), "Safari"),
    ];

    [GeneratedRegex(@"Edg/(\d+)")] private static partial Regex EdgeRe();
    [GeneratedRegex(@"Firefox/(\d+)")] private static partial Regex FirefoxRe();
    [GeneratedRegex(@"Chrome/(\d+)")] private static partial Regex ChromeRe();
    [GeneratedRegex(@"Version/(\d+)[\d.]* .*Safari/")] private static partial Regex SafariRe();
}

/// <summary>
/// The daily anchor object (NFR-AUD-01): <c>{tenant, date, seq, hash, prevAnchorHash}</c> in canonical JSON; its SHA-256 is the anchor hash the
/// next day's anchor names, so anchors form their own chain. The stored object adds the signature over the canonical body.
/// </summary>
public static class AnchorDocument
{
    public static string Body(Guid tenantId, DateOnly date, long seq, byte[]? headHash, byte[]? prevAnchorHash) => CanonicalJson.Write(new JsonObject
    {
        ["tenant"] = tenantId.ToString(),
        ["date"] = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["seq"] = seq,
        ["hash"] = Hex.Of(headHash),
        ["prevAnchorHash"] = prevAnchorHash is null ? null : Hex.Of(prevAnchorHash),
    });

    public static byte[] Hash(string body) => SHA256.HashData(Encoding.UTF8.GetBytes(body));

    public static string Signed(string body, string signatureBase64, string signer, string fingerprint)
    {
        var o = (JsonObject)JsonNode.Parse(body)!;
        o["signature"] = signatureBase64;
        o["signer"] = signer;
        o["certFingerprint"] = fingerprint;
        return CanonicalJson.Write(o);
    }

    public static string ObjectKey(Guid tenantId, DateOnly date) => string.Create(CultureInfo.InvariantCulture, $"{tenantId}/anchors/{date:yyyy}/{date:yyyy-MM-dd}.json");
}

/// <summary>One file of a pack ZIP in the manifest.</summary>
public sealed record ManifestFile(string Path, string Sha256, long Size);

/// <summary>manifest.json of an evidence pack: every file with its SHA-256, the pack metadata, the chain head at generation and the anchor reference.</summary>
public static class PackManifest
{
    public static string Build(IReadOnlyDictionary<string, object?> pack, IReadOnlyList<ManifestFile> files, long headSeq, string headHash,
        string? anchorDate, string? anchorHash)
    {
        var meta = new JsonObject();
        foreach (var (k, v) in pack) meta[k] = v switch
        {
            null => null,
            string s => s,
            IEnumerable<string> list => new JsonArray([.. list.Select(x => (JsonNode?)JsonValue.Create(x))]),
            int i => i,
            long l => l,
            _ => v.ToString(),
        };
        var o = new JsonObject
        {
            ["format"] = "epms-evidence-pack/1",
            ["pack"] = meta,
            ["auditChain"] = new JsonObject { ["headSeq"] = headSeq, ["headHash"] = headHash },
            ["anchor"] = anchorDate is null ? null : new JsonObject { ["date"] = anchorDate, ["hash"] = anchorHash },
            ["files"] = new JsonArray([.. files.OrderBy(f => f.Path, StringComparer.Ordinal)
                .Select(f => (JsonNode?)new JsonObject { ["path"] = f.Path, ["sha256"] = f.Sha256, ["size"] = f.Size })]),
        };
        return CanonicalJson.Write(o);
    }

    /// <summary>A path inside the ZIP: no rooted paths, no "..", only safe characters (codes and labels come from tenant data).</summary>
    public static string SafeSegment(string s)
    {
        var clean = new string(s.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-').ToArray()).Trim('.', '-');
        while (clean.Contains("..", StringComparison.Ordinal)) clean = clean.Replace("..", ".", StringComparison.Ordinal);
        return clean.Length == 0 ? "item" : clean.Length > 80 ? clean[..80] : clean;
    }
}

/// <summary>Elevated-access windows (IAM-06): duration limits, start/end, and the live status at a point in time.</summary>
public static class ElevatedWindow
{
    public const int DefaultMaxDays = 30;

    public static bool DurationValid(int days, int maxDays) => days >= 1 && days <= maxDays;

    public static (DateTimeOffset Start, DateTimeOffset End) Open(DateTimeOffset approvedAt, int days) => (approvedAt, approvedAt.AddDays(days));

    /// <summary>A grant gives access only while active and inside its window (enforced at read time, so expiry needs no job to take effect).</summary>
    public static bool IsLive(ElevatedAccess g, DateTimeOffset now) =>
        g.Status == ElevatedStatus.Active && g.StartsAt <= now && g.EndsAt > now;

    public static bool Expired(ElevatedAccess g, DateTimeOffset now) => g.Status == ElevatedStatus.Active && g.EndsAt <= now;
}

/// <summary>Audit retention (AUD-02, BR-16): monthly partitions, cold after 13 months, never dropped before the retention years or under legal hold.</summary>
public static class RetentionPlan
{
    public const int ColdAfterMonths = 13;
    public const int MinimumYears = 7;

    public static string PartitionName(DateOnly month) => $"audit_event_y{month.Year:D4}m{month.Month:D2}";

    public static DateOnly MonthOf(DateTimeOffset at) => new(at.UtcDateTime.Year, at.UtcDateTime.Month, 1);

    public static bool IsCold(DateOnly month, DateTimeOffset now) => month.AddMonths(ColdAfterMonths) <= MonthOf(now);

    /// <summary>True only when the whole month is older than the retention (at least 7 years) and no legal hold covers it.</summary>
    public static bool MayDrop(DateOnly month, DateTimeOffset now, int retentionYears, bool underLegalHold) =>
        !underLegalHold && month.AddMonths(1).AddYears(Math.Max(retentionYears, MinimumYears)) <= DateOnly.FromDateTime(now.UtcDateTime);

    /// <summary>The partitions to create ahead (this month and the next <paramref name="ahead"/>).</summary>
    public static IReadOnlyList<string> Upcoming(DateTimeOffset now, int ahead = 2) =>
        Enumerable.Range(0, ahead + 1).Select(i => PartitionName(MonthOf(now).AddMonths(i))).ToList();
}

/// <summary>Auto names for packs ("CSCF · 2026-01-01 → 2026-12-03").</summary>
public static class PackNaming
{
    public static string Name(string scopeLabel, DateOnly from, DateOnly to) =>
        string.Create(CultureInfo.InvariantCulture, $"{(scopeLabel.Length > 120 ? scopeLabel[..120] : scopeLabel)} · {from:yyyy-MM-dd} → {to:yyyy-MM-dd}");
}
