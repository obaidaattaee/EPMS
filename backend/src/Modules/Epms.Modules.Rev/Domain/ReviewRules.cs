namespace Epms.Modules.Rev.Domain;

public static class ReviewStages
{
    public const string None = "none", Due = "due", Escalated = "escalated";
    private const int DueRank = 100_000, EscalatedRank = 200_000;

    /// <summary>"d{n}" for a reminder n days before the date.</summary>
    public static string Before(int days) => $"d{days}";

    /// <summary>Stages only move forward: an earlier reminder (more days before) has a lower rank.</summary>
    public static int Rank(string stage) => stage switch
    {
        None => 0,
        Due => DueRank,
        Escalated => EscalatedRank,
        _ when stage.Length > 1 && stage[0] == 'd' && int.TryParse(stage.AsSpan(1), out var n) => DueRank - n,
        _ => 0,
    };
}

/// <summary>One dated step of the tenant's review rule (from M02 <c>IReminderPolicy.ScheduleAsync("review", due)</c>).</summary>
public sealed record ReviewMilestone(DateOnly Date, int OffsetDays, string Action, string Target)
{
    public bool IsEscalation => Action == "escalate";
    public string Stage => IsEscalation ? ReviewStages.Escalated : OffsetDays < 0 ? ReviewStages.Before(-OffsetDays) : ReviewStages.Due;
}

public sealed record OutcomeInput(string? Outcome, string? Notes);

/// <summary>Pure review rules (REV-01..03, BR-08). No numbers: offsets and periods are passed in from tenant configuration.</summary>
public static class ReviewRules
{
    /// <summary>
    /// REV-01: anchor + frequency in calendar months. A day that doesn't exist in the target month falls back to the month's last day
    /// (2026-02-28 anchor stays the 28th; 2028-02-29 + 12 months → 2029-02-28; 2026-08-31 + 6 months → 2027-02-28).
    /// </summary>
    public static DateOnly NextReviewDate(DateOnly anchor, int frequencyMonths) => anchor.AddMonths(frequencyMonths);

    /// <summary>A cycle opens on the first milestone's day (the earliest reminder), or at once when the date is already close or past.</summary>
    public static bool ShouldOpen(DateOnly today, IReadOnlyList<ReviewMilestone> milestones, DateOnly due) =>
        milestones.Count == 0 ? today >= due : today >= milestones.Min(m => m.Date);

    /// <summary>
    /// Milestones that have arrived and weren't handled: those before today, and today's when sending is allowed (after the send hour in the
    /// tenant's time zone). Only the latest reminder and the latest escalation are sent; the older ones are marked handled without a message.
    /// </summary>
    public static (IReadOnlyList<ReviewMilestone> Send, IReadOnlyList<ReviewMilestone> Skip) Arrived(IReadOnlyList<ReviewMilestone> milestones,
        DateOnly today, bool sendToday, Func<ReviewMilestone, bool> handled)
    {
        var arrived = milestones.Where(m => (m.Date < today || (m.Date == today && sendToday)) && !handled(m)).OrderBy(m => m.Date).ToList();
        var send = new List<ReviewMilestone>();
        var skip = new List<ReviewMilestone>();
        foreach (var family in arrived.GroupBy(m => m.IsEscalation))
        {
            var list = family.ToList();
            send.Add(list[^1]);
            skip.AddRange(list.Take(list.Count - 1));
        }
        return (send.OrderBy(m => m.Date).ToList(), skip);
    }

    /// <summary>The stage after these milestones: never backwards.</summary>
    public static string Advance(string current, IEnumerable<ReviewMilestone> reached)
    {
        var best = current;
        foreach (var m in reached)
            if (ReviewStages.Rank(m.Stage) > ReviewStages.Rank(best)) best = m.Stage;
        return best;
    }

    /// <summary>
    /// BR-08 escalation target: the head of the owner's unit, walking up while the head is the owner (or the unit has none).
    /// <paramref name="chain"/> is the owner's unit then its ancestors, nearest first. Null → alert the policy administrators.
    /// </summary>
    public static Guid? EscalationTarget(Guid ownerId, IReadOnlyList<(string Code, Guid? Head)> chain) =>
        chain.Select(u => u.Head).FirstOrDefault(h => h is { } id && id != ownerId);

    public static int DaysOverdue(DateOnly due, DateOnly today) => today > due ? today.DayNumber - due.DayNumber : 0;

    /// <summary>REV-03: field errors for an outcome; empty when valid. Retire needs notes (the reason).</summary>
    public static Dictionary<string, string[]> Validate(OutcomeInput input, int notesMax)
    {
        var errors = new Dictionary<string, string[]>();
        if (input.Outcome is null || !Outcomes.All.Contains(input.Outcome)) errors["outcome"] = ["review_outcome_invalid"];
        if (input.Outcome == Outcomes.Retire && string.IsNullOrWhiteSpace(input.Notes)) errors["notes"] = ["review_notes_required"];
        if (input.Notes is { Length: var n } && n > notesMax) errors["notes"] = ["review_notes_too_long"];
        return errors;
    }

    /// <summary>On time = the outcome was recorded on or before the due date (tenant day).</summary>
    public static bool OnTime(DateOnly due, DateOnly decidedOn) => decidedOn <= due;
}

/// <summary>A version as the retention job sees it.</summary>
public sealed record RetentionCandidate(Guid VersionId, Guid DocumentId, string DocumentCode, string TypeCode, string DepartmentCode, string Status,
    DateOnly? EndedOn, DateOnly? ArchivedOn, bool Purged, bool IsCurrentPublished);

public sealed record HoldScope(Guid Id, string ScopeType, string? ScopeRef);

/// <summary>Retention rules (REV-05, NFR-RET-01, BR-13). Periods come from the type rule and M02 retention years.</summary>
public static class RetentionRules
{
    /// <summary>What the job should do with a version today, or null. Never drafts, never the version in force, never a purged one.</summary>
    public static string? Due(RetentionCandidate v, int archiveAfterMonths, int purgeAfterMonths, DateOnly today)
    {
        if (v.IsCurrentPublished || v.Purged) return null;
        if (v.Status is "superseded" or "retired")
            return v.EndedOn is { } ended && ended.AddMonths(archiveAfterMonths) <= today ? RetentionActions.Archive : null;
        if (v.Status == "archived")
            return (v.EndedOn ?? v.ArchivedOn) is { } from && from.AddMonths(purgeAfterMonths) <= today ? RetentionActions.Purge : null;
        return null;
    }

    /// <summary>Active holds that cover the version's document (document code, type, department, or the whole tenant).</summary>
    public static IReadOnlyList<Guid> MatchingHolds(RetentionCandidate v, IEnumerable<HoldScope> activeHolds) =>
        activeHolds.Where(h => h.ScopeType switch
        {
            HoldScopes.Tenant => true,
            HoldScopes.Document => string.Equals(h.ScopeRef, v.DocumentCode, StringComparison.OrdinalIgnoreCase),
            HoldScopes.DocumentType => string.Equals(h.ScopeRef, v.TypeCode, StringComparison.OrdinalIgnoreCase),
            HoldScopes.OrgUnit => string.Equals(h.ScopeRef, v.DepartmentCode, StringComparison.OrdinalIgnoreCase),
            _ => false,
        }).Select(h => h.Id).ToList();
}
