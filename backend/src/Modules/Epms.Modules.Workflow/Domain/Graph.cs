using System.Text.Json;
using System.Text.Json.Serialization;
using Epms.Modules.Workflow.Contracts;

namespace Epms.Modules.Workflow.Domain;

public static class NodeKinds
{
    public const string Step = "step", Parallel = "parallel", Condition = "condition";
}

public static class Rules
{
    public const string All = "all", Any = "any", Quorum = "quorum";
    public static readonly string[] Values = [All, Any, Quorum];
}

public static class AssigneeTypes
{
    /// <summary><c>owner</c>: the subject's owner (the document owner; M14 exceptions).</summary>
    public const string User = "user", Role = "role", Head = "head", Group = "group", Owner = "owner";
    public static readonly string[] Values = [User, Role, Head, Group, Owner];
}

/// <summary>Who a step goes to. <c>head</c>: <see cref="Unit"/> is <c>document</c> (the document's department), <c>owner</c> (the owner's unit) or a unit code.</summary>
public sealed record AssigneeSpec(string Type, Guid? UserId = null, Guid? RoleId = null, string? Unit = null, Guid? GroupId = null)
{
    public bool IsComplete => Type switch
    {
        AssigneeTypes.User => UserId is not null,
        AssigneeTypes.Role => RoleId is not null,
        AssigneeTypes.Head => !string.IsNullOrWhiteSpace(Unit),
        AssigneeTypes.Group => GroupId is not null,
        AssigneeTypes.Owner => true,
        _ => false,
    };
}

public static class EscalationTargets
{
    public const string Manager = "line_manager", Role = "role", Chain = "chain";
}

/// <summary>Escalation: level 1 goes to the assignee's manager (or the role / first chain entry), later levels up the chain every N days.</summary>
public sealed record EscalationSpec(string Type = EscalationTargets.Manager, Guid? RoleId = null, IReadOnlyList<Guid>? Chain = null, bool Reassign = false);

/// <summary>Condition on subject facts: <c>classification</c>, <c>change_class</c>, <c>doc_type</c>, <c>risk_rating</c>, <c>risk</c> or <c>metadata.&lt;key&gt;</c>.</summary>
public sealed record ConditionSpec(string Field, string Op, string Value);

/// <summary>
/// A node of the structured graph. Steps carry an assignee, parallel blocks hold step branches side by side, conditions hold a Yes lane and a
/// No lane. Lanes run top to bottom, so every node is reachable and every path ends at End by construction (validation checks the rest).
/// </summary>
public sealed record WfNode
{
    public string Id { get; init; } = "";
    public string Kind { get; init; } = NodeKinds.Step;
    public string NameEn { get; init; } = "";
    public string NameAr { get; init; } = "";
    // Step
    public AssigneeSpec? Assignee { get; init; }
    public AssigneeSpec? Fallback { get; init; }
    public int SlaDays { get; init; } = 3;
    public int? EscalateAfterDays { get; init; } = 2;
    public EscalationSpec? Escalation { get; init; }
    // Step (several resolved people) and parallel (branches)
    public string Rule { get; init; } = Rules.Any;
    public int? QuorumN { get; init; }
    // Parallel
    public IReadOnlyList<WfNode>? Branches { get; init; }
    // Condition
    public ConditionSpec? Condition { get; init; }
    public IReadOnlyList<WfNode>? Yes { get; init; }
    public IReadOnlyList<WfNode>? No { get; init; }
}

public sealed record WfGraph(IReadOnlyList<WfNode> Nodes)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static WfGraph Parse(string json) => JsonSerializer.Deserialize<WfGraph>(json, Json) ?? new WfGraph([]);
    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Every node, depth first (branches and lanes included).</summary>
    public IEnumerable<WfNode> All() => Walk(Nodes);

    private static IEnumerable<WfNode> Walk(IEnumerable<WfNode> nodes)
    {
        foreach (var n in nodes)
        {
            yield return n;
            foreach (var c in Walk(n.Branches ?? [])) yield return c;
            foreach (var c in Walk(n.Yes ?? [])) yield return c;
            foreach (var c in Walk(n.No ?? [])) yield return c;
        }
    }

    public WfNode? Find(string id) => All().FirstOrDefault(n => n.Id == id);

    /// <summary>"s" sequential step, "p" parallel, "c" condition, in reading order of the top lane (list glyphs).</summary>
    public IReadOnlyList<string> Glyphs() => Nodes.Select(n => n.Kind switch { NodeKinds.Parallel => "p", NodeKinds.Condition => "c", _ => "s" }).ToList();
}

public sealed record GraphError(string? NodeId, string Code);

/// <summary>Template selector (WF-01): first active template whose selector matches, ties by priority.</summary>
public sealed record Selector(IReadOnlyList<string>? DocTypes = null, IReadOnlyList<string>? ChangeClasses = null, IReadOnlyList<string>? Classifications = null,
    IReadOnlyList<string>? RiskRatings = null, decimal? RiskMin = null, decimal? RiskMax = null, bool? FastTrack = null)
{
    public static Selector Parse(string json) => JsonSerializer.Deserialize<Selector>(json, WfGraph.Json) ?? new Selector();
    public string ToJson() => JsonSerializer.Serialize(this, WfGraph.Json);

    public bool Matches(SubjectFacts f, bool fastTrack)
    {
        static bool In(IReadOnlyList<string>? list, string? v) => list is not { Count: > 0 } || (v is not null && list.Contains(v, StringComparer.OrdinalIgnoreCase));
        if (FastTrack is { } ft && ft != fastTrack) return false;
        if (!In(DocTypes, f.DocTypeCode) || !In(ChangeClasses, f.ChangeClass) || !In(Classifications, f.Classification)) return false;
        if (!In(RiskRatings, f.Fields.GetValueOrDefault("risk_rating"))) return false;
        if (RiskMin is { } min && (f.Risk is not { } r1 || r1 < min)) return false;
        if (RiskMax is { } max && (f.Risk is not { } r2 || r2 > max)) return false;
        return true;
    }

    /// <summary>How specific the selector is (more filled parts win over a catch-all when priorities tie).</summary>
    public int Specificity => new object?[] { DocTypes is { Count: > 0 } ? 1 : null, ChangeClasses is { Count: > 0 } ? 1 : null, Classifications is { Count: > 0 } ? 1 : null,
        RiskRatings is { Count: > 0 } ? 1 : null, RiskMin, RiskMax, FastTrack }.Count(x => x is not null);
}

public static class GraphRules
{
    /// <summary>Fields a condition may test besides <c>metadata.*</c> keys of the tenant schema.</summary>
    public static readonly string[] BuiltInFields = ["classification", "change_class", "doc_type", "risk_rating", "risk", "department"];
    public static readonly string[] Ops = ["eq", "neq", "in", "gte", "lte"];

    /// <summary>
    /// Publish validation: at least one step, unique ids, names, a complete assignee on every step, SLA ≥ 1, parallel blocks with ≥ 2 branches
    /// and a valid rule (quorum N between 1 and the branch count), conditions on known fields with a known operator.
    /// </summary>
    public static IReadOnlyList<GraphError> Validate(WfGraph g, IReadOnlyCollection<string> metadataKeys)
    {
        var errors = new List<GraphError>();
        if (!g.All().Any(n => n.Kind == NodeKinds.Step)) errors.Add(new(null, "no_steps"));
        foreach (var dup in g.All().GroupBy(n => n.Id).Where(x => string.IsNullOrWhiteSpace(x.Key) || x.Count() > 1)) errors.Add(new(dup.Key, "duplicate_id"));
        Check(g.Nodes, errors, metadataKeys, inParallel: false);
        return errors;
    }

    private static void Check(IEnumerable<WfNode> nodes, List<GraphError> errors, IReadOnlyCollection<string> metadataKeys, bool inParallel)
    {
        foreach (var n in nodes)
        {
            switch (n.Kind)
            {
                case NodeKinds.Step:
                    if (string.IsNullOrWhiteSpace(n.NameEn) || string.IsNullOrWhiteSpace(n.NameAr)) errors.Add(new(n.Id, "name_required"));
                    if (n.Assignee is not { IsComplete: true } a || !AssigneeTypes.Values.Contains(a.Type)) errors.Add(new(n.Id, "missing_assignee"));
                    if (n.Fallback is { IsComplete: false }) errors.Add(new(n.Id, "invalid_fallback"));
                    if (n.SlaDays is < 1 or > 90) errors.Add(new(n.Id, "sla_invalid"));
                    if (n.EscalateAfterDays is < 1 or > 90) errors.Add(new(n.Id, "escalation_invalid"));
                    if (!inParallel && !Rules.Values.Contains(n.Rule)) errors.Add(new(n.Id, "rule_invalid"));
                    if (n.Rule == Rules.Quorum && n.QuorumN is not > 0) errors.Add(new(n.Id, "quorum_invalid"));
                    if (n.Escalation is { Type: EscalationTargets.Role, RoleId: null } or { Type: EscalationTargets.Chain, Chain: null or { Count: 0 } })
                        errors.Add(new(n.Id, "escalation_target_missing"));
                    break;
                case NodeKinds.Parallel when inParallel:
                    errors.Add(new(n.Id, "nested_parallel"));
                    break;
                case NodeKinds.Parallel:
                    var branches = n.Branches ?? [];
                    if (string.IsNullOrWhiteSpace(n.NameEn) || string.IsNullOrWhiteSpace(n.NameAr)) errors.Add(new(n.Id, "name_required"));
                    if (branches.Count < 2) errors.Add(new(n.Id, "too_few_branches"));
                    if (!Rules.Values.Contains(n.Rule)) errors.Add(new(n.Id, "rule_invalid"));
                    if (n.Rule == Rules.Quorum && n.QuorumN is not > 0) errors.Add(new(n.Id, "quorum_invalid"));
                    if (n.Rule == Rules.Quorum && n.QuorumN > branches.Count) errors.Add(new(n.Id, "quorum_exceeds_branches"));
                    foreach (var kind in branches.Where(b => b.Kind != NodeKinds.Step).Select(b => b.Kind).Distinct())
                        errors.Add(new(n.Id, kind == NodeKinds.Parallel ? "nested_parallel" : "branch_not_step"));
                    Check(branches.Where(b => b.Kind == NodeKinds.Step), errors, metadataKeys, inParallel: true);
                    break;
                case NodeKinds.Condition:
                    if (n.Condition is not { } c) { errors.Add(new(n.Id, "condition_missing")); break; }
                    if (!IsKnownField(c.Field, metadataKeys)) errors.Add(new(n.Id, "unknown_field"));
                    if (!Ops.Contains(c.Op)) errors.Add(new(n.Id, "unknown_operator"));
                    if (string.IsNullOrWhiteSpace(c.Value)) errors.Add(new(n.Id, "condition_value_missing"));
                    Check(n.Yes ?? [], errors, metadataKeys, inParallel);
                    Check(n.No ?? [], errors, metadataKeys, inParallel);
                    break;
                default:
                    errors.Add(new(n.Id, "unknown_kind"));
                    break;
            }
        }
    }

    public static bool IsKnownField(string field, IReadOnlyCollection<string> metadataKeys) =>
        BuiltInFields.Contains(field) || (field.StartsWith("metadata.", StringComparison.Ordinal) && metadataKeys.Contains(field["metadata.".Length..]));

    public static string? ValueOf(SubjectFacts f, string field) => field switch
    {
        "classification" => f.Classification,
        "change_class" => f.ChangeClass,
        "doc_type" => f.DocTypeCode,
        "department" => f.DepartmentCode,
        "risk" => f.Risk?.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "risk_rating" => f.Fields.GetValueOrDefault("risk_rating"),
        _ when field.StartsWith("metadata.", StringComparison.Ordinal) => f.Fields.GetValueOrDefault(field["metadata.".Length..]),
        _ => null,
    };

    public static bool Evaluate(ConditionSpec c, SubjectFacts f)
    {
        var v = ValueOf(f, c.Field);
        var values = c.Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        static bool Num(string? s, out decimal d) => decimal.TryParse(s, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out d);
        return c.Op switch
        {
            "eq" => string.Equals(v, c.Value.Trim(), StringComparison.OrdinalIgnoreCase),
            "neq" => !string.Equals(v, c.Value.Trim(), StringComparison.OrdinalIgnoreCase),
            "in" => v is not null && values.Contains(v, StringComparer.OrdinalIgnoreCase),
            "gte" => Num(v, out var a) && Num(c.Value, out var b) && a >= b,
            "lte" => Num(v, out var x) && Num(c.Value, out var y) && x <= y,
            _ => false,
        };
    }
}

/// <summary>One stage of an instance's route: a single step or a parallel block. Conditions are resolved when the instance starts.</summary>
public sealed record PlannedStage(string NodeId, string Kind, string NameEn, string NameAr, string Rule, int? QuorumN, IReadOnlyList<WfNode> Units);

public sealed record PlannedCondition(string NodeId, string NameEn, string NameAr, bool Outcome, int BeforeStage);

public sealed record RoutePlan(IReadOnlyList<PlannedStage> Stages, IReadOnlyList<PlannedCondition> Conditions);

public static class Planner
{
    /// <summary>
    /// The route for these facts: conditions pick their lane now (subject facts are frozen at submit), steps and parallel blocks become stages.
    /// Fast-track appends the executive step unless the template is itself a fast-track route (WF-08).
    /// </summary>
    public static RoutePlan Plan(WfGraph g, SubjectFacts facts, WfNode? fastTrackExec, WfNode? independent = null)
    {
        var stages = new List<PlannedStage>();
        var conditions = new List<PlannedCondition>();
        Add(g.Nodes, facts, stages, conditions);
        if (fastTrackExec is not null) stages.Add(new PlannedStage(fastTrackExec.Id, NodeKinds.Step, fastTrackExec.NameEn, fastTrackExec.NameAr, Rules.Any, null, [fastTrackExec]));
        if (independent is not null) stages.Add(new PlannedStage(independent.Id, NodeKinds.Step, independent.NameEn, independent.NameAr, Rules.Any, null, [independent]));
        return new RoutePlan(stages, conditions);
    }

    /// <summary>Step names in reading order of the top lane (conditions show both lanes' first steps as they come).</summary>
    public static IReadOnlyList<TemplateStepLabel> Labels(WfGraph g) =>
        g.All().Where(n => n.Kind is NodeKinds.Step or NodeKinds.Parallel && !IsBranch(g, n)).Select(n => new TemplateStepLabel(n.NameEn, n.NameAr)).ToList();

    private static bool IsBranch(WfGraph g, WfNode n) => g.All().Any(p => p.Branches?.Contains(n) == true);

    private static void Add(IEnumerable<WfNode> nodes, SubjectFacts facts, List<PlannedStage> stages, List<PlannedCondition> conditions)
    {
        foreach (var n in nodes)
        {
            switch (n.Kind)
            {
                case NodeKinds.Step:
                    stages.Add(new PlannedStage(n.Id, NodeKinds.Step, n.NameEn, n.NameAr, n.Rule, n.QuorumN, [n]));
                    break;
                case NodeKinds.Parallel:
                    stages.Add(new PlannedStage(n.Id, NodeKinds.Parallel, n.NameEn, n.NameAr, n.Rule, n.QuorumN, n.Branches ?? []));
                    break;
                case NodeKinds.Condition when n.Condition is { } c:
                    var outcome = GraphRules.Evaluate(c, facts);
                    conditions.Add(new PlannedCondition(n.Id, n.NameEn, n.NameAr, outcome, stages.Count));
                    Add((outcome ? n.Yes : n.No) ?? [], facts, stages, conditions);
                    break;
            }
        }
    }

    /// <summary>Approvals needed out of <paramref name="total"/> for a rule (any = 1, all = total, quorum = N capped at total).</summary>
    public static int Needed(string rule, int? quorumN, int total) => rule switch
    {
        Rules.All => total,
        Rules.Quorum => Math.Clamp(quorumN ?? 1, 1, Math.Max(total, 1)),
        _ => Math.Min(1, total),
    };
}
