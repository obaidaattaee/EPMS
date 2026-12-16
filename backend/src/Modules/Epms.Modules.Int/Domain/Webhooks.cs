using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Epms.Modules.Int.Domain;

/// <summary>
/// API-06 signature: <c>EPMS-Signature: t={unix seconds},v1={hex HMAC-SHA256(secret, t + "." + body)}</c>. Receivers recompute the HMAC over the raw
/// body and reject a timestamp older than their tolerance (default 5 minutes), which stops replays of a captured request.
/// </summary>
public static class WebhookSignature
{
    public const string Header = "EPMS-Signature";
    public const string EventIdHeader = "EPMS-Event-Id";
    public const string AttemptHeader = "EPMS-Delivery-Attempt";
    public static readonly TimeSpan DefaultTolerance = TimeSpan.FromMinutes(5);

    public static string Sign(string secret, long timestamp, string body)
    {
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp.ToString(CultureInfo.InvariantCulture)}.{body}"));
        return $"t={timestamp.ToString(CultureInfo.InvariantCulture)},v1={Convert.ToHexStringLower(mac)}";
    }

    /// <summary>Verifies a header against the body: constant-time comparison, any of several v1 values (secret rotation), timestamp tolerance.</summary>
    public static bool Verify(string secret, string? header, string body, DateTimeOffset now, TimeSpan? tolerance = null)
    {
        if (string.IsNullOrWhiteSpace(header)) return false;
        long? t = null;
        var candidates = new List<string>();
        foreach (var part in header.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var (k, v) = (part[..eq], part[(eq + 1)..]);
            if (k == "t" && long.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var ts)) t = ts;
            else if (k == "v1") candidates.Add(v);
        }
        if (t is null || candidates.Count == 0) return false;
        if (Math.Abs(now.ToUnixTimeSeconds() - t.Value) > (tolerance ?? DefaultTolerance).TotalSeconds) return false;
        var expected = Encoding.ASCII.GetBytes(Sign(secret, t.Value, body).Split(",v1=")[1]);
        return candidates.Any(c => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(c), expected));
    }
}

/// <summary>
/// Retry schedule (API-06): exponential from 1 minute, capped at 4 hours between attempts, for 24 hours after the first attempt of the current
/// window; after that the delivery is dead. A replay starts a new window.
/// </summary>
public static class WebhookBackoff
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);
    public static readonly TimeSpan First = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan Cap = TimeSpan.FromHours(4);

    /// <summary>Delay after failed attempt number <paramref name="attempt"/> of the window (1-based): 1, 2, 4, 8 … minutes, capped.</summary>
    public static TimeSpan DelayAfter(int attempt)
    {
        var minutes = Math.Pow(2, Math.Clamp(attempt - 1, 0, 20)) * First.TotalMinutes;
        return TimeSpan.FromMinutes(Math.Min(minutes, Cap.TotalMinutes));
    }

    /// <summary>When to try next, or null when the next try would fall outside the 24-hour window (the delivery becomes dead).</summary>
    public static DateTimeOffset? Next(DateTimeOffset windowStartedAt, int attemptInWindow, DateTimeOffset now)
    {
        var next = now + DelayAfter(attemptInWindow);
        return next - windowStartedAt > Window ? null : next;
    }

    /// <summary>The whole schedule of a window that never succeeds (docs and tests): offsets of each attempt from the first.</summary>
    public static IReadOnlyList<TimeSpan> Schedule()
    {
        var list = new List<TimeSpan> { TimeSpan.Zero };
        var at = TimeSpan.Zero;
        for (var attempt = 1; ; attempt++)
        {
            at += DelayAfter(attempt);
            if (at > Window) return list;
            list.Add(at);
        }
    }
}

/// <summary>The public webhook catalogue (§3) and subscription patterns with wildcards (<c>exception.*</c>, <c>*</c>).</summary>
public static class WebhookCatalogue
{
    public const string DocumentPublished = "document.published", DocumentRetired = "document.retired",
        TaskAssigned = "workflow.task.assigned", TaskCompleted = "workflow.task.completed",
        AttestationCompleted = "attestation.completed", AttestationOverdue = "attestation.overdue",
        ReviewDue = "review.due", ReviewOverdue = "review.overdue",
        ExceptionApproved = "exception.approved", ExceptionExpiring = "exception.expiring", ExceptionExpired = "exception.expired",
        ViolationCreated = "violation.created", UserProvisioned = "user.provisioned", UserDeprovisioned = "user.deprovisioned",
        Ping = "webhook.test";

    public static readonly string[] Events =
    [
        DocumentPublished, DocumentRetired, TaskAssigned, TaskCompleted, AttestationCompleted, AttestationOverdue, ReviewDue, ReviewOverdue,
        ExceptionApproved, ExceptionExpiring, ExceptionExpired, ViolationCreated, UserProvisioned, UserDeprovisioned,
    ];

    /// <summary>A valid subscription pattern: a catalogue event, a prefix wildcard that matches at least one event, or <c>*</c>.</summary>
    public static bool IsValidPattern(string pattern) =>
        pattern == "*" || Events.Contains(pattern) || (pattern.EndsWith(".*", StringComparison.Ordinal) && Events.Any(e => Matches(pattern, e)));

    public static bool Matches(string pattern, string eventType)
    {
        if (pattern == "*" || pattern == eventType) return true;
        if (!pattern.EndsWith(".*", StringComparison.Ordinal)) return false;
        var prefix = pattern[..^1]; // keep the dot: "exception." never matches "exceptions.x"
        return eventType.StartsWith(prefix, StringComparison.Ordinal);
    }

    public static bool MatchesAny(IEnumerable<string> patterns, string eventType) =>
        eventType == Ping || patterns.Any(p => Matches(p, eventType));
}
