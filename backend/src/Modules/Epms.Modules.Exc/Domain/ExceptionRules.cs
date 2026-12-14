namespace Epms.Modules.Exc.Domain;

public static class ExceptionStatuses
{
    public const string Draft = "draft", Pending = "pending", Approved = "approved", Rejected = "rejected", Expired = "expired", Closed = "closed",
        Revoked = "revoked";
    public static readonly string[] All = [Draft, Pending, Approved, Rejected, Expired, Closed, Revoked];
    /// <summary>States that still apply to the document (BR-22 closes them when it is retired).</summary>
    public static readonly string[] Open = [Draft, Pending, Approved, Expired];
    public static bool IsTerminal(string s) => s is Rejected or Closed or Revoked;
}

public static class RiskLevels
{
    public const string Low = "low", Medium = "medium", High = "high", Critical = "critical";
    public static readonly string[] All = [Low, Medium, High, Critical];

    /// <summary>Score = likelihood × impact (1..25): ≥17 critical, ≥10 high, ≥5 medium, else low (same as the generated column).</summary>
    public static string Of(int score) => score >= 17 ? Critical : score >= 10 ? High : score >= 5 ? Medium : Low;
}

public static class CloseReasons
{
    public const string Remediated = "remediated", ClosedEarly = "closed_early", Renewed = "renewed", DocumentRetired = "document_retired", Withdrawn = "withdrawn";
}

public static class EventTypes
{
    public const string Created = "created", Submitted = "submitted", Routed = "routed", SodAdjusted = "sod_adjusted", Approved = "approved",
        Rejected = "rejected", Expiring = "expiring", Expired = "expired", Closed = "closed", Revoked = "revoked", RenewalRequested = "renewal_requested",
        Renewed = "renewed", Updated = "updated", Imported = "imported", Cancelled = "cancelled";
}

/// <summary>SRS §6.5 as a table: every legal move, nothing else (unit-tested to 100% of the transitions).</summary>
public static class ExceptionStateMachine
{
    private static readonly Dictionary<string, string[]> Moves = new()
    {
        [ExceptionStatuses.Draft] = [ExceptionStatuses.Pending, ExceptionStatuses.Closed],
        [ExceptionStatuses.Pending] = [ExceptionStatuses.Approved, ExceptionStatuses.Rejected, ExceptionStatuses.Closed],
        // Approved → Pending is the renewal record (EXC-05): the original keeps its history and stays Approved until the renewal is decided.
        [ExceptionStatuses.Approved] = [ExceptionStatuses.Expired, ExceptionStatuses.Closed, ExceptionStatuses.Revoked],
        [ExceptionStatuses.Expired] = [ExceptionStatuses.Closed],
        [ExceptionStatuses.Rejected] = [],
        [ExceptionStatuses.Closed] = [],
        [ExceptionStatuses.Revoked] = [],
    };

    public static bool CanMove(string from, string to) => Moves.TryGetValue(from, out var tos) && tos.Contains(to);

    public static IReadOnlyList<string> Next(string from) => Moves.TryGetValue(from, out var tos) ? tos : [];

    /// <summary>Throws <see cref="InvalidTransitionException"/> (409 invalid_transition) for any other move.</summary>
    public static void Ensure(string from, string to)
    {
        if (!CanMove(from, to)) throw new InvalidTransitionException(from, to);
    }

    /// <summary>Renewal is requested from an Approved exception inside the reminder window, or from an Expired one (EXC-05).</summary>
    public static bool CanRenew(string status, DateOnly expiry, DateOnly today, int windowDays) =>
        status == ExceptionStatuses.Expired || (status == ExceptionStatuses.Approved && expiry.DayNumber - today.DayNumber <= windowDays);
}

public sealed class InvalidTransitionException(string from, string to) : Exception($"{from} → {to} is not allowed")
{
    public string From { get; } = from;
    public string To { get; } = to;
}

public static class ExceptionPeriod
{
    public const int DefaultMaxMonths = 12;
    public static readonly int[] DefaultReminderDays = [30];
    public static readonly int[] DurationChoices = [3, 6, 12];
    /// <summary>The register's "Expiring in 30 days" KPI window.</summary>
    public const int ExpiringKpiDays = 30;
    /// <summary>My Tasks marks an approval "due soon" this many days before its SLA.</summary>
    public const int TaskDueSoonDays = 2;

    /// <summary>Expiry = start + months, clamped to the month's last day (31 Jan + 1 month = 28/29 Feb).</summary>
    public static DateOnly Expiry(DateOnly start, int months) => start.AddMonths(months);

    /// <summary>The durations a requester may pick: the standard choices up to the tenant maximum, plus the maximum itself.</summary>
    public static IReadOnlyList<int> Choices(int maxMonths) => DurationChoices.Where(m => m < maxMonths).Append(maxMonths).Distinct().Order().ToList();

    /// <summary>A renewal starts the day after the original expires.</summary>
    public static DateOnly RenewalStart(DateOnly originalExpiry) => originalExpiry.AddDays(1);
}

/// <summary>A routing rule: document type (null = any) and risk level → workflow template.</summary>
public sealed record RoutingCandidate(Guid Id, string? DocumentTypeCode, string RiskLevel, Guid TemplateId, int Priority);

public static class Routing
{
    /// <summary>The most specific rule wins: type + risk, then risk only; ties by priority. Null when no rule matches (the engine's selector decides).</summary>
    public static RoutingCandidate? Pick(IEnumerable<RoutingCandidate> rules, string typeCode, string riskLevel) =>
        rules.Where(r => r.RiskLevel == riskLevel && (r.DocumentTypeCode is null || r.DocumentTypeCode == typeCode))
            .OrderBy(r => r.DocumentTypeCode is null ? 1 : 0).ThenBy(r => r.Priority).FirstOrDefault();
}

/// <summary>
/// BR-09 while the SoD policy is on: if every step of the resolved route could be decided by the requester's direct manager (the manager is
/// a possible approver at each step), the manager would approve alone, so an independent step is added before the instance starts.
/// </summary>
public static class SodAdjustment
{
    public static bool Needed(bool policyOn, Guid? requesterManager, IReadOnlyList<IReadOnlyList<Guid>> stepPeople)
    {
        if (!policyOn || requesterManager is not { } m || stepPeople.Count == 0) return false;
        return stepPeople.All(p => p.Contains(m));
    }
}
