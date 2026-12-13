using Epms.Modules.Iam.Contracts;
using Epms.Modules.Pub.Contracts;

namespace Epms.Modules.Pub.Domain;

/// <summary>
/// What the evaluator needs besides the people: unit codes with their sub-units, and the members of the groups the lines name.
/// Built once per evaluation by the resolver, so the evaluation itself stays a pure function.
/// </summary>
public sealed record AudienceContext(IReadOnlyDictionary<string, IReadOnlySet<string>> UnitWithDescendants,
    IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> GroupMembers);

public sealed record AudienceResult(IReadOnlySet<Guid> Members, IReadOnlyList<int> Deltas);

/// <summary>
/// The audience rule (PUB-02): union of the include lines minus union of the exclude lines, over active people only.
/// "Everyone" means every active internal person; external people are reached only by naming them, their group or another attribute.
/// </summary>
public static class AudienceEvaluator
{
    public const string Include = "include", Exclude = "exclude";

    public static AudienceResult Evaluate(IReadOnlyList<AudienceLine> lines, IReadOnlyList<PersonFacts> people, AudienceContext ctx)
    {
        var matches = lines.Select(l => people.Where(p => Matches(l, p, ctx)).Select(p => p.Id).ToHashSet()).ToList();
        var included = new HashSet<Guid>();
        var excluded = new HashSet<Guid>();
        var deltas = new int[lines.Count];
        // Include deltas: the people a line adds to the earlier includes. Exclude deltas: the included people a line removes that no earlier
        // exclude removed. The deltas add up to the total.
        for (var i = 0; i < lines.Count; i++)
            if (lines[i].Mode != Exclude)
            {
                var before = included.Count;
                included.UnionWith(matches[i]);
                deltas[i] = included.Count - before;
            }
        for (var i = 0; i < lines.Count; i++)
            if (lines[i].Mode == Exclude)
            {
                var removed = matches[i].Where(id => included.Contains(id) && !excluded.Contains(id)).ToList();
                excluded.UnionWith(removed);
                deltas[i] = -removed.Count;
            }
        included.ExceptWith(excluded);
        return new AudienceResult(included, deltas);
    }

    /// <summary>Whether one person is in the audience (dynamic re-evaluation of a single joiner or mover).</summary>
    public static bool Contains(IReadOnlyList<AudienceLine> lines, PersonFacts person, AudienceContext ctx) =>
        lines.Any(l => l.Mode != Exclude && Matches(l, person, ctx)) && !lines.Any(l => l.Mode == Exclude && Matches(l, person, ctx));

    public static bool Matches(AudienceLine line, PersonFacts p, AudienceContext ctx) => line.Attr switch
    {
        AudienceAttributes.All => !p.IsExternal,
        AudienceAttributes.OrgUnit => p.OrgUnitCode is { } u && line.Values.Any(v =>
            string.Equals(v, u, StringComparison.OrdinalIgnoreCase) || (line.IncludeDescendants && ctx.UnitWithDescendants.TryGetValue(v, out var all) && all.Contains(u))),
        AudienceAttributes.Role => p.RoleIds.Any(r => line.Values.Contains(r.ToString(), StringComparer.OrdinalIgnoreCase)),
        AudienceAttributes.JobTitle => p.JobTitleEn is { } t && line.Values.Contains(t, StringComparer.OrdinalIgnoreCase),
        AudienceAttributes.Location => p.LocationId is { } loc && line.Values.Contains(loc.ToString(), StringComparer.OrdinalIgnoreCase),
        AudienceAttributes.Group => line.Values.Any(v => Guid.TryParse(v, out var g) && ctx.GroupMembers.TryGetValue(g, out var m) && m.Contains(p.Id)),
        AudienceAttributes.EmploymentType => line.Values.Contains(p.EmploymentType, StringComparer.OrdinalIgnoreCase),
        AudienceAttributes.User => line.Values.Contains(p.Id.ToString(), StringComparer.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>Shape errors of the lines, or null. Restricted documents may include only named people and groups (BR-11).</summary>
    public static string? Check(IReadOnlyList<AudienceLine> lines, string classification)
    {
        if (lines.Count > 50) return "audience_too_large";
        foreach (var l in lines)
        {
            if (l.Mode is not (Include or Exclude)) return "audience_invalid";
            if (!AudienceAttributes.Every.Contains(l.Attr)) return "audience_invalid";
            if (l.Attr != AudienceAttributes.All && l.Values.Count == 0) return "audience_value_required";
            if ((l.Attr is AudienceAttributes.Group or AudienceAttributes.User or AudienceAttributes.Role or AudienceAttributes.Location)
                && l.Values.Any(v => !Guid.TryParse(v, out _))) return "audience_invalid";
        }
        if (classification == "restricted" && lines.Any(l => l.Mode == Include && !AudienceAttributes.RestrictedIncludes.Contains(l.Attr)))
            return "restricted_requires_explicit";
        return null;
    }
}

/// <summary>Publish prerequisites (BR-01, BR-14, LOC-04, PUB-04): every failing check becomes a blocker code.</summary>
public static class PublishGate
{
    public const int MassThreshold = 500;
    public const int InlineMaterialiseLimit = 5000;
    public const int DefaultDueDays = 14;

    public sealed record Facts(string VersionStatus, bool HasApprovalRecord, bool HasOwner, bool HasClassification, bool HasReviewDate,
        bool Scheduled, DateTimeOffset? EffectiveAt, DateTimeOffset Now, string ChangeClass, bool Silent, bool AttestationRequired,
        bool AttestationMandatory, int AudienceCount, IReadOnlyList<string> BlockingLanguages, bool DueDaysValid, bool FrequencyValid,
        bool LiveForVersion, bool QuizNotReady = false);

    public static IReadOnlyList<string> Blockers(Facts f)
    {
        var b = new List<string>();
        if (f.VersionStatus != "approved" || !f.HasApprovalRecord) b.Add("not_approved");
        if (f.LiveForVersion) b.Add("already_scheduled");
        if (!f.HasOwner) b.Add("owner_missing");
        if (!f.HasClassification) b.Add("classification_missing");
        if (!f.HasReviewDate) b.Add("review_date_missing");
        if (f.Scheduled && f.EffectiveAt is null) b.Add("effective_date_missing");
        if (f.Scheduled && f.EffectiveAt is { } at && at <= f.Now) b.Add("effective_date_past");
        if (f.Silent && f.ChangeClass != "minor") b.Add("silent_major_not_allowed");
        if (f.AttestationMandatory && !f.AttestationRequired) b.Add("attestation_mandatory");
        if (f.AttestationRequired && f.AudienceCount == 0) b.Add("audience_required");
        if (!f.DueDaysValid) b.Add("due_days_invalid");
        if (!f.FrequencyValid) b.Add("frequency_invalid");
        if (f.AttestationRequired && f.QuizNotReady) b.Add("quiz_not_ready");
        b.AddRange(f.BlockingLanguages.Select(l => $"translation_not_current:{l}"));
        return b;
    }

    /// <summary>BR-24 / SDC-20: more than 500 people needs the typed count back.</summary>
    public static bool NeedsMassConfirm(int count) => count > MassThreshold;

    /// <summary>Default minimum reading time at 200 words a minute, at least one minute (rounded up to whole minutes).</summary>
    public static int ReadingSeconds(int words) => Math.Max(1, (int)Math.Ceiling(words / 200.0)) * 60;

    /// <summary>"Acknowledge by": the effective day plus the due days (calendar days, BR-06).</summary>
    public static DateOnly AcknowledgeBy(DateOnly effective, int dueDays) => effective.AddDays(dueDays);
}

/// <summary>PUB-05: a retirement can be undone for 10 minutes after it was requested.</summary>
public static class UndoWindow
{
    public static readonly TimeSpan Length = TimeSpan.FromMinutes(10);
    public static DateTimeOffset Until(DateTimeOffset requestedAt) => requestedAt + Length;
    public static bool IsOpen(DateTimeOffset undoUntil, DateTimeOffset now) => now < undoUntil;
}
