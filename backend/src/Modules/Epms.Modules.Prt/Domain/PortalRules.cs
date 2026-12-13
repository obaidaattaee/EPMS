using Epms.Kernel.Tasks;

namespace Epms.Modules.Prt.Domain;

/// <summary>A candidate hero tile (M12 §7.1). <paramref name="Available"/> is decided by permission; the value may be a count or a percentage.</summary>
public sealed record StatCandidate(string Key, bool Available, int Value, string Href, string Tone, bool Percent = false);

/// <summary>Pure rules of the portal home (unit tested).</summary>
public static class PortalRules
{
    /// <summary>Hero tiles in priority order (M12 §7.1); the first four available ones are shown.</summary>
    public static readonly string[] StatOrder = ["attest", "approve", "publish", "drafts", "overdue", "team", "campaigns", "done_year"];
    public const int MaxStats = 4;

    public static IReadOnlyList<StatCandidate> SelectStats(IEnumerable<StatCandidate> candidates)
    {
        var byKey = candidates.Where(c => c.Available).ToDictionary(c => c.Key);
        return [.. StatOrder.Where(byKey.ContainsKey).Select(k => byKey[k]).Take(MaxStats)];
    }

    /// <summary>Morning 05:00–11:59, afternoon 12:00–16:59, evening otherwise (tenant time).</summary>
    public static string Greeting(int hour) => hour is >= 5 and < 12 ? "morning" : hour is >= 12 and < 17 ? "afternoon" : "evening";

    private static readonly string[] Titles = ["dr", "dr.", "eng", "eng.", "prof", "prof.", "mr", "mr.", "ms", "ms.", "mrs", "mrs.", "د.", "م.", "أ.", "أ.د.", "د", "م"];

    /// <summary>The greeting name: the first name, or the full name when the display name starts with a title ("Dr. Huda …").</summary>
    public static string GreetingName(string displayName)
    {
        var name = displayName.Trim();
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return name;
        return Titles.Contains(parts[0].ToLowerInvariant()) ? name : parts[0];
    }

    /// <summary>Overdue first, then by due date (none last), then a stable key order.</summary>
    public static IReadOnlyList<TaskItem> Sort(IEnumerable<TaskItem> items) =>
        [.. items.OrderBy(i => i.Status == TaskStatuses.Overdue ? 0 : 1).ThenBy(i => i.Due ?? DateTimeOffset.MaxValue).ThenBy(i => i.Key, StringComparer.Ordinal)];

    /// <summary>Whole percent, half away from zero (7 of 12 → 58).</summary>
    public static int Pct(int part, int whole) => whole <= 0 ? 0 : (int)Math.Round(100m * part / whole, MidpointRounding.AwayFromZero);

    /// <summary>Counts per type for the tabs, in tab order, types with no rows left out ("all" is always first).</summary>
    public static IReadOnlyList<(string Type, int Count)> Tabs(IReadOnlyCollection<TaskItem> items)
    {
        var counts = items.GroupBy(i => i.Type).ToDictionary(g => g.Key, g => g.Count());
        var known = TaskTypes.Order.Where(counts.ContainsKey).Select(t => (t, counts[t]));
        var other = counts.Keys.Where(k => !TaskTypes.Order.Contains(k)).Order(StringComparer.Ordinal).Select(t => (t, counts[t]));
        return [("all", items.Count), .. known, .. other];
    }
}

public static class QuestionRules
{
    public const int BodyMin = 5, BodyMax = 2000, AnswerMax = 4000, FaqMax = 2000;

    public static string? BodyError(string? body) =>
        string.IsNullOrWhiteSpace(body) ? "required" : body.Trim().Length < BodyMin ? "too_short" : body.Trim().Length > BodyMax ? "too_long" : null;

    /// <summary>The language a question is written in: Arabic when it has Arabic letters, else English (the reading language may differ).</summary>
    public static string LanguageOf(string text) => text.Any(c => c is >= '\u0600' and <= '\u06FF' or >= '\u0750' and <= '\u077F') ? "ar" : "en";

    public static string? AnswerError(string? body) =>
        string.IsNullOrWhiteSpace(body) ? "required" : body.Trim().Length > AnswerMax ? "too_long" : null;
}
