using System.Text;
using System.Text.Json.Nodes;
using Epms.Modules.Lib.Contracts;

namespace Epms.Modules.Lib.Domain;

/// <summary>Document-level status transitions (LIB-04, SRS §6.3).</summary>
public static class StatusTransitions
{
    private static readonly HashSet<(string From, string To)> Allowed =
    [
        (DocumentStatuses.Draft, DocumentStatuses.InReview),             // M08 submit
        (DocumentStatuses.InReview, DocumentStatuses.Approved),          // M08 approve
        (DocumentStatuses.InReview, DocumentStatuses.Draft),             // M08 return / reject
        (DocumentStatuses.Approved, DocumentStatuses.Published),         // M09 publish
        (DocumentStatuses.Approved, DocumentStatuses.Draft),             // M09 withdraw
        (DocumentStatuses.Published, DocumentStatuses.UnderRevision),    // M04 new draft
        (DocumentStatuses.UnderRevision, DocumentStatuses.Published),    // M09 new version published
        (DocumentStatuses.Published, DocumentStatuses.Retired),          // M09 retire
        (DocumentStatuses.Retired, DocumentStatuses.Archived),           // M13 retention
    ];

    public static bool IsAllowed(string from, string to) => Allowed.Contains((from, to));
    public static IReadOnlyCollection<(string From, string To)> All => Allowed;
}

/// <summary>Overdue is a derived flag (UI-03): review date passed while the document is in force.</summary>
public static class Overdue
{
    public static bool Is(string status, DateOnly? nextReview, DateOnly today) =>
        nextReview is { } d && d < today && status is DocumentStatuses.Published or DocumentStatuses.UnderRevision;
}

/// <summary>BR-13: only drafts that were never approved can be deleted.</summary>
public static class DeleteRule
{
    public static bool CanDelete(string status, bool everApproved) => status == DocumentStatuses.Draft && !everApproved;
}

/// <summary>LIB-01 / LIB-07 relation and hierarchy checks.</summary>
public static class RelationRules
{
    /// <summary>Error code for a new relation, or null when it is allowed. <paramref name="existing"/> holds every relation of the tenant.</summary>
    public static string? Check(Guid from, Guid to, string kind, IReadOnlyCollection<(Guid From, Guid To, string Kind)> existing)
    {
        if (!RelationKinds.All.Contains(kind)) return "invalid_kind";
        if (from == to) return "self_relation";
        if (existing.Any(e => e.From == from && e.To == to && e.Kind == kind)) return "duplicate_relation";
        if (kind == RelationKinds.Supersedes && Reaches(to, from, existing.Where(e => e.Kind == RelationKinds.Supersedes).ToList())) return "supersedes_cycle";
        return null;
    }

    private static bool Reaches(Guid start, Guid target, List<(Guid From, Guid To, string Kind)> edges)
    {
        var seen = new HashSet<Guid>();
        var queue = new Queue<Guid>([start]);
        while (queue.Count > 0)
        {
            var n = queue.Dequeue();
            if (n == target) return true;
            if (!seen.Add(n)) continue;
            foreach (var e in edges.Where(e => e.From == n)) queue.Enqueue(e.To);
        }
        return false;
    }

    /// <summary>The parent's type must be one the child's type allows (M02 document_type.parent_type_codes).</summary>
    public static bool ParentAllowed(string parentType, IReadOnlyCollection<string> allowedParentTypes) => allowedParentTypes.Contains(parentType);

    /// <summary>Inverse labels for display on the other document.</summary>
    public static string Inverse(string kind) => kind switch
    {
        RelationKinds.Supports => "supported_by",
        RelationKinds.Supersedes => "superseded_by",
        RelationKinds.References => "referenced_by",
        RelationKinds.Implements => "implemented_by",
        _ => kind,
    };
}

/// <summary>Compiles a <see cref="DocRule"/> to SQL, to an OpenSearch query and to an in-memory check.</summary>
public static class RuleCompiler
{
    private static readonly string[] MultiValued = [RuleFields.Acl, RuleFields.Reviewers];

    private static string SqlColumn(string field, string alias) => field switch
    {
        RuleFields.Status => $"{alias}.status",
        RuleFields.Classification => $"{alias}.classification",
        RuleFields.Owner => $"{alias}.owner_id::text",
        RuleFields.Acl => $"{alias}.acl",
        RuleFields.Reviewers => $"{alias}.reviewer_ids::text[]",
        RuleFields.Department => $"{alias}.department_code",
        RuleFields.Attestation => $"(CASE WHEN {alias}.attestation_required THEN 'true' ELSE 'false' END)",
        RuleFields.Id => $"{alias}.id::text",
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
    };

    public static string SearchField(string field) => field switch
    {
        RuleFields.Status => "status",
        RuleFields.Classification => "classification",
        RuleFields.Owner => "owner_id",
        RuleFields.Acl => "acl",
        RuleFields.Reviewers => "reviewer_ids",
        RuleFields.Department => "department",
        RuleFields.Attestation => "attestation_required",
        RuleFields.Id => "id",
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
    };

    /// <summary>
    /// A SQL predicate over the document table (alias <paramref name="alias"/>). Named text[] parameters are appended to
    /// <paramref name="parameters"/>; the caller binds them (the domain stays free of the database driver).
    /// </summary>
    public static string ToSql(DocRule rule, List<(string Name, string[] Values)> parameters, string alias = "d")
    {
        switch (rule)
        {
            case var r when DocRule.IsTrue(r): return "TRUE";
            case var r when DocRule.IsFalse(r): return "FALSE";
            case InRule i:
            {
                var name = $"vr{parameters.Count}";
                parameters.Add((name, i.Values.ToArray()));
                var col = SqlColumn(i.Field, alias);
                return MultiValued.Contains(i.Field) ? $"({col} && @{name}::text[])" : $"({col} = ANY(@{name}::text[]))";
            }
            case AnyOfRule a: return "(" + string.Join(" OR ", a.Rules.Select(x => ToSql(x, parameters, alias))) + ")";
            case AllOfRule a: return "(" + string.Join(" AND ", a.Rules.Select(x => ToSql(x, parameters, alias))) + ")";
            case NotRule n: return $"(NOT {ToSql(n.Rule, parameters, alias)})";
            default: throw new NotSupportedException(rule.GetType().Name);
        }
    }

    /// <summary>An OpenSearch query clause.</summary>
    public static JsonObject ToSearch(DocRule rule)
    {
        switch (rule)
        {
            case var r when DocRule.IsTrue(r): return new JsonObject { ["match_all"] = new JsonObject() };
            case var r when DocRule.IsFalse(r): return new JsonObject { ["match_none"] = new JsonObject() };
            case InRule i:
                return new JsonObject { ["terms"] = new JsonObject { [SearchField(i.Field)] = new JsonArray(i.Values.Select(v => (JsonNode)v).ToArray()) } };
            case AnyOfRule a:
                return new JsonObject { ["bool"] = new JsonObject { ["should"] = new JsonArray(a.Rules.Select(x => (JsonNode)ToSearch(x)).ToArray()), ["minimum_should_match"] = 1 } };
            case AllOfRule a:
                return new JsonObject { ["bool"] = new JsonObject { ["filter"] = new JsonArray(a.Rules.Select(x => (JsonNode)ToSearch(x)).ToArray()) } };
            case NotRule n:
                return new JsonObject { ["bool"] = new JsonObject { ["must_not"] = new JsonArray(ToSearch(n.Rule)) } };
            default: throw new NotSupportedException(rule.GetType().Name);
        }
    }

    public static bool Evaluate(DocRule rule, DocFacts f) => rule switch
    {
        var r when DocRule.IsTrue(r) => true,
        var r when DocRule.IsFalse(r) => false,
        InRule i => Values(i.Field, f).Any(v => i.Values.Contains(v)),
        AnyOfRule a => a.Rules.Any(x => Evaluate(x, f)),
        AllOfRule a => a.Rules.All(x => Evaluate(x, f)),
        NotRule n => !Evaluate(n.Rule, f),
        _ => throw new NotSupportedException(rule.GetType().Name),
    };

    private static IEnumerable<string> Values(string field, DocFacts f) => field switch
    {
        RuleFields.Status => [f.Status],
        RuleFields.Classification => [f.Classification],
        RuleFields.Owner => [f.OwnerId.ToString()],
        RuleFields.Acl => f.Acl,
        RuleFields.Reviewers => f.ReviewerIds.Select(r => r.ToString()),
        RuleFields.Department => [f.DepartmentCode],
        RuleFields.Attestation => [f.AttestationRequired ? "true" : "false"],
        RuleFields.Id => [f.Id.ToString()],
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
    };
}

/// <summary>Who is asking: the inputs of the visibility rule.</summary>
public sealed record Viewer(Guid UserId, bool IsExternal, IReadOnlySet<string> PublishedScopes, IReadOnlySet<string> DraftScopes,
    IReadOnlyCollection<Guid> GroupIds, IReadOnlyList<Epms.Kernel.Security.ElevatedGrant>? Elevations = null)
{
    /// <summary>ACL entries that name this viewer: the user, their groups, and their place in a publication audience (M09, <c>aud:</c>).</summary>
    public IReadOnlyList<string> Principals => [$"user:{UserId}", $"aud:{UserId}", .. GroupIds.Select(g => $"group:{g}")];
}

/// <summary>
/// LIB-10 / BR-11 / SDC-14, the single definition of "who may see a document" (M03 §5.3):
/// status rule (doc.view_published for published/retired, doc.view_drafts with scope otherwise), then classification:
/// Restricted needs explicit assignment (user or group) whatever the role; External users only ever see assigned documents.
/// The owner of a document always counts as assigned to it.
/// </summary>
public static class VisibilityRule
{
    public static DocRule For(Viewer v)
    {
        var me = v.UserId.ToString();
        var assigned = DocRule.Any(DocRule.In(RuleFields.Acl, [.. v.Principals]), DocRule.In(RuleFields.Owner, me));

        var p = v.PublishedScopes;
        // "aud" means the document's audience (M09). Until M09 every internal member of staff is in every audience.
        var publishedAllowed = p.Contains("all") || p.Contains("view") || (p.Contains("aud") && !v.IsExternal)
            ? DocRule.True
            : p.Contains("asg") || p.Contains("aud") ? assigned : DocRule.False;
        var publishedSide = DocRule.All(DocRule.In(RuleFields.Status, DocumentStatuses.PublishedSide), publishedAllowed);

        var d = v.DraftScopes;
        var draftAllowed = d.Contains("all") || d.Contains("view") ? DocRule.True : DocRule.Any(
            d.Contains("own") || d.Contains("own_docs") ? DocRule.In(RuleFields.Owner, me) : DocRule.False,
            d.Contains("asg") ? DocRule.In(RuleFields.Reviewers, me) : DocRule.False);
        var draftSide = d.Count == 0 ? DocRule.False : DocRule.All(DocRule.In(RuleFields.Status, DocumentStatuses.DraftSide), draftAllowed);

        var status = DocRule.Any(publishedSide, draftSide);
        var classification = v.IsExternal
            ? assigned
            : DocRule.Any(DocRule.Not(DocRule.In(RuleFields.Classification, Classifications.Restricted)), assigned);
        var rule = DocRule.All(status, classification);

        // IAM-06 (M18): an active elevated-access grant adds read access to the published side of its documents — named ones, or those of its
        // org units up to its classification ceiling — whatever the viewer's own scopes. Nothing else widens.
        var elevated = Elevated(v.Elevations);
        return elevated is null ? rule : DocRule.Any(rule, DocRule.All(DocRule.In(RuleFields.Status, DocumentStatuses.PublishedSide), elevated));
    }

    /// <summary>Classifications up to and including the ceiling (public &lt; internal &lt; confidential &lt; restricted).</summary>
    public static string[] UpTo(string ceiling)
    {
        var i = Array.IndexOf(Classifications.All, ceiling);
        return i < 0 ? [] : Classifications.All[..(i + 1)];
    }

    private static DocRule? Elevated(IReadOnlyList<Epms.Kernel.Security.ElevatedGrant>? grants)
    {
        if (grants is not { Count: > 0 }) return null;
        var parts = new List<DocRule>();
        foreach (var g in grants)
        {
            if (g.DocumentIds.Count > 0) parts.Add(DocRule.In(RuleFields.Id, [.. g.DocumentIds.Select(d => d.ToString())]));
            if (g.OrgUnits.Count > 0 && UpTo(g.ClassificationCeiling) is { Length: > 0 } classes)
                parts.Add(DocRule.All(DocRule.In(RuleFields.Department, [.. g.OrgUnits]), DocRule.In(RuleFields.Classification, classes)));
        }
        return parts.Count == 0 ? null : DocRule.Any([.. parts]);
    }
}

/// <summary>
/// Arabic search normalization (M03 §5.5), mirrored by the index analyzer: strips diacritics and tatweel, folds alef variants
/// to bare alef, alef maqsura to ya and ta marbuta to ha.
/// </summary>
public static class ArabicNormalizer
{
    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch is >= 'ً' and <= 'ْ' or 'ٰ' or 'ـ') continue; // tashkeel, superscript alef, tatweel
            sb.Append(ch switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا', // أ إ آ ٱ → ا
                'ى' => 'ي',                                      // ى → ي
                'ة' => 'ه',                                      // ة → ه
                _ => ch,
            });
        }
        return sb.ToString();
    }
}
