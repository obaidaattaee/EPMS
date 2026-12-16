using System.Text.RegularExpressions;

namespace Epms.Modules.Ten.Domain;

/// <summary>Feature keys a plan can switch (TEN-04), from the mockup's plans and tenant pages.</summary>
public static class FeatureKeys
{
    public const string AiAssistant = "ai.assistant";
    public const string AiAuthoring = "ai.authoring";
    public const string Exceptions = "exceptions";
    public const string Violations = "violations";
    public const string PortalExternal = "portal.external";
    public const string DocsPublic = "docs.public";
    public const string SiemStreaming = "siem.streaming";
    public const string ApiPublic = "api.public";
    public const string HostingDedicated = "hosting.dedicated";
    public const string Byok = "byok";

    public static readonly IReadOnlyList<string> All =
        [AiAssistant, AiAuthoring, Exceptions, Violations, PortalExternal, DocsPublic, SiemStreaming, ApiPublic, HostingDedicated, Byok];

    public static bool Known(string key) => All.Contains(key);
}

public static class Editions
{
    public static readonly IReadOnlyList<string> All = ["shared", "dedicated", "onprem"];
}

/// <summary>Subdomain rules (TEN-07): lowercase [a-z0-9-]{3,30}, no leading/trailing hyphen, not reserved.</summary>
public static class SubdomainRules
{
    private static readonly Regex Shape = new("^[a-z0-9](?:[a-z0-9-]{1,28})[a-z0-9]$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static readonly IReadOnlySet<string> Reserved = new HashSet<string>(StringComparer.Ordinal)
    {
        "www", "api", "admin", "operator", "operators", "app", "apps", "auth", "login", "sso", "keycloak", "mail", "smtp", "status",
        "health", "docs", "static", "cdn", "assets", "help", "support", "billing", "platform", "console", "root", "system", "internal",
        "test", "localhost", "epms", "public", "bff", "collab", "grafana", "metrics",
    };

    /// <summary>null when valid; otherwise "invalid" or "reserved".</summary>
    public static string? Check(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "invalid";
        if (name != name.Trim().ToLowerInvariant() || !Shape.IsMatch(name) || name.Contains("--", StringComparison.Ordinal)) return "invalid";
        return Reserved.Contains(name) ? "reserved" : null;
    }
}

/// <summary>Custom domains (TEN-07): a host name the customer owns, never under the platform's own base domains.</summary>
public static class CustomDomainRules
{
    private static readonly Regex Host = new(@"^(?=.{4,253}$)([a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Canonical form: trimmed, no trailing dot, IDN to punycode, lower case (so look-alike spellings compare equal).</summary>
    public static string? Normalize(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain)) return null;
        try { return new System.Globalization.IdnMapping().GetAscii(domain.Trim().TrimEnd('.')).ToLowerInvariant(); }
        catch (ArgumentException) { return null; }
    }

    public static string? Check(string? domain, IEnumerable<string> baseDomains)
    {
        var d = Normalize(domain);
        if (d is null) return "invalid";
        if (!Host.IsMatch(d)) return "invalid";
        foreach (var b in baseDomains)
        {
            var bd = b.Trim('.').ToLowerInvariant();
            if (d == bd || d.EndsWith("." + bd, StringComparison.Ordinal)) return "reserved";
        }
        return null;
    }
}

public sealed record QuotaUse(string Kind, long Used, long? Limit)
{
    /// <summary>Whole percent, rounded down (80% means 80.0 or more); 0 when unlimited.</summary>
    public int Pct => Limit is null or <= 0 ? 0 : (int)Math.Min(999, Used * 100 / Limit.Value);
}

/// <summary>TEN-05 thresholds: which alerts should be open for a usage, so raising is idempotent (no daily repeats).</summary>
public static class QuotaMath
{
    public static readonly int[] Thresholds = [80, 100];

    public static IReadOnlyList<int> Reached(QuotaUse use) => Thresholds.Where(t => use.Limit is > 0 && use.Pct >= t).ToList();

    /// <summary>Alerts to raise (reached, not open) and to clear (open, no longer reached).</summary>
    public static (IReadOnlyList<int> Raise, IReadOnlyList<int> Clear) Diff(QuotaUse use, IReadOnlyCollection<int> open)
    {
        var reached = Reached(use);
        return (reached.Where(t => !open.Contains(t)).ToList(), open.Where(t => !reached.Contains(t)).ToList());
    }

    /// <summary>A create is refused only when the quota is already used up, or this create would pass it.</summary>
    public static bool Blocks(long used, long? limit, long adding) => limit is not null && used + Math.Max(1, adding) > limit.Value;
}

/// <summary>Plan vs override (TEN-04): an override wins; otherwise the plan's value; unknown keys are off.</summary>
public static class FeatureResolution
{
    public sealed record Flag(string Key, bool Enabled, bool PlanEnabled, bool Overridden, string? Reason);

    public static IReadOnlyList<Flag> Resolve(IReadOnlyDictionary<string, bool> plan, IReadOnlyDictionary<string, (bool Enabled, string Reason)> overrides) =>
        FeatureKeys.All.Select(k =>
        {
            var p = plan.TryGetValue(k, out var v) && v;
            return overrides.TryGetValue(k, out var o) ? new Flag(k, o.Enabled, p, o.Enabled != p, o.Reason) : new Flag(k, p, p, false, null);
        }).ToList();
}

/// <summary>TEN-09 grant windows: only an approved request with now inside [starts, ends) is a grant.</summary>
public static class GrantWindow
{
    public static readonly int[] AllowedHours = [2, 4, 8];

    public static bool IsActive(string status, DateTimeOffset? starts, DateTimeOffset? ends, DateTimeOffset now) =>
        status == "approved" && starts is { } s && ends is { } e && now >= s && now < e;

    public static (DateTimeOffset Starts, DateTimeOffset Ends) Open(DateTimeOffset now, int hours) =>
        AllowedHours.Contains(hours) ? (now, now.AddHours(hours)) : throw new ArgumentOutOfRangeException(nameof(hours));

    public static int? RemainingMinutes(string status, DateTimeOffset? starts, DateTimeOffset? ends, DateTimeOffset now) =>
        IsActive(status, starts, ends, now) ? (int)Math.Ceiling((ends!.Value - now).TotalMinutes) : null;

    /// <summary>The status a list shows: an approved request whose window has ended reads as expired.</summary>
    public static string Effective(string status, DateTimeOffset? ends, DateTimeOffset now) =>
        status == "approved" && ends is { } e && now >= e ? "expired" : status;
}

/// <summary>TEN-08: the typed name must equal the tenant name exactly, case included (no trimming either).</summary>
public static class ConfirmName
{
    public static bool Matches(string? typed, string tenantName) => typed is not null && string.Equals(typed, tenantName, StringComparison.Ordinal);
}

/// <summary>Data regions this platform knows (only those configured in a deployment are offered, TEN-02).</summary>
public sealed record RegionInfo(string Key, string NameEn, string NameAr, string CityEn, string CityAr, string NoteEn, string NoteAr);

public static class Regions
{
    public static readonly IReadOnlyList<RegionInfo> Known =
    [
        new("ksa", "Saudi Arabia", "المملكة العربية السعودية", "Riyadh", "الرياض", "CST-registered", "مسجّل لدى هيئة الاتصالات"),
        new("uae", "United Arab Emirates", "الإمارات العربية المتحدة", "Dubai", "دبي", "", ""),
        new("eu", "European Union", "الاتحاد الأوروبي", "Frankfurt", "فرانكفورت", "GDPR", "اللائحة العامة لحماية البيانات"),
    ];
}

/// <summary>Onboarding checklist steps (TEN-06), in order.</summary>
public static class OnboardingSteps
{
    public static readonly IReadOnlyList<string> All = ["admin", "languages", "branding", "sso", "org_data", "frameworks"];
}
