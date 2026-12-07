using Epms.Modules.Workflow.Contracts;
using Epms.Modules.Workflow.Domain;

namespace Epms.Modules.Workflow.Tests;

internal static class F
{
    public static readonly string[] MetadataKeys = ["risk_rating", "regulatory_reference"];

    public static SubjectFacts Facts(string type = "POL", string cls = "major", string? classification = "internal", string? risk = "medium", decimal? score = null) =>
        new(SubjectKinds.DocumentVersion, Guid.NewGuid(), "POL-IT-0012", "Acceptable Use Policy", "سياسة الاستخدام المقبول", "h1", Guid.NewGuid(), [],
            type, cls, classification, "IT", null, null, score, risk is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["risk_rating"] = risk });

    public static WfNode Step(string id, AssigneeSpec? who = null, int sla = 3) =>
        new() { Id = id, Kind = NodeKinds.Step, NameEn = id, NameAr = "خطوة", Assignee = who ?? new AssigneeSpec(AssigneeTypes.Head, Unit: "document"), SlaDays = sla };

    public static WfNode Parallel(string id, string rule, int? quorum, params WfNode[] branches) =>
        new() { Id = id, Kind = NodeKinds.Parallel, NameEn = id, NameAr = "متوازي", Rule = rule, QuorumN = quorum, Branches = branches };

    public static WfNode Condition(string id, ConditionSpec c, WfNode[] yes, WfNode[] no) =>
        new() { Id = id, Kind = NodeKinds.Condition, NameEn = id, NameAr = "شرط", Condition = c, Yes = yes, No = no };
}

public sealed class GraphValidationTests
{
    private static IReadOnlyList<string> Codes(params WfNode[] nodes) => GraphRules.Validate(new WfGraph(nodes), F.MetadataKeys).Select(e => e.Code).ToList();

    [Fact]
    public void A_simple_valid_graph_has_no_errors() => Assert.Empty(Codes(F.Step("a"), F.Step("b")));

    [Fact]
    public void Empty_graph_needs_a_step() => Assert.Contains("no_steps", Codes());

    [Fact]
    public void Duplicate_ids_are_rejected() => Assert.Contains("duplicate_id", Codes(F.Step("a"), F.Step("a")));

    [Fact]
    public void Step_without_a_complete_assignee_is_rejected()
    {
        Assert.Contains("missing_assignee", Codes(F.Step("a") with { Assignee = null }));
        Assert.Contains("missing_assignee", Codes(F.Step("a", new AssigneeSpec(AssigneeTypes.User))));
    }

    [Fact]
    public void Names_in_both_languages_are_required() => Assert.Contains("name_required", Codes(F.Step("a") with { NameAr = "" }));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Sla_must_be_at_least_one_working_day(int sla) => Assert.Contains("sla_invalid", Codes(F.Step("a", sla: sla)));

    [Fact]
    public void Parallel_needs_two_branches() => Assert.Contains("too_few_branches", Codes(F.Parallel("p", Rules.All, null, F.Step("a"))));

    [Fact]
    public void Quorum_cannot_exceed_the_branch_count() =>
        Assert.Contains("quorum_exceeds_branches", Codes(F.Parallel("p", Rules.Quorum, 3, F.Step("a"), F.Step("b"))));

    [Fact]
    public void Quorum_needs_n() => Assert.Contains("quorum_invalid", Codes(F.Parallel("p", Rules.Quorum, null, F.Step("a"), F.Step("b"))));

    [Fact]
    public void Parallel_blocks_cannot_nest() =>
        Assert.Contains("nested_parallel", Codes(F.Parallel("p", Rules.All, null, F.Step("a"), F.Parallel("q", Rules.All, null, F.Step("b"), F.Step("c")))));

    [Fact]
    public void Condition_on_an_unknown_field_is_rejected() =>
        Assert.Contains("unknown_field", Codes(F.Condition("c", new ConditionSpec("metadata.nope", "eq", "x"), [F.Step("a")], [])));

    [Fact]
    public void Condition_on_a_tenant_metadata_key_is_accepted() =>
        Assert.Empty(Codes(F.Condition("c", new ConditionSpec("metadata.regulatory_reference", "eq", "NCA"), [F.Step("a")], [F.Step("b")])));

    [Fact]
    public void Condition_with_an_unknown_operator_is_rejected() =>
        Assert.Contains("unknown_operator", Codes(F.Condition("c", new ConditionSpec("classification", "like", "x"), [F.Step("a")], [])));

    [Fact]
    public void Errors_carry_the_node_id()
    {
        var errors = GraphRules.Validate(new WfGraph([F.Step("ok"), F.Step("bad") with { Assignee = null }]), F.MetadataKeys);
        Assert.All(errors, e => Assert.Equal("bad", e.NodeId));
    }

    [Fact]
    public void Graph_round_trips_through_json()
    {
        var g = new WfGraph([F.Step("a"), F.Parallel("p", Rules.Quorum, 1, F.Step("b"), F.Step("c")), F.Condition("c1", new ConditionSpec("risk", "gte", "10"), [F.Step("d")], [])]);
        var back = WfGraph.Parse(g.ToJson());
        Assert.Equal(g.All().Select(n => n.Id), back.All().Select(n => n.Id));
        Assert.Equal(1, back.Nodes[1].QuorumN);
    }
}

public sealed class SelectorTests
{
    [Fact]
    public void Empty_selector_matches_everything() => Assert.True(new Selector().Matches(F.Facts(), false));

    [Fact]
    public void Doc_type_and_change_class_filter()
    {
        var s = new Selector(DocTypes: ["POL"], ChangeClasses: ["major"]);
        Assert.True(s.Matches(F.Facts("POL", "major"), false));
        Assert.False(s.Matches(F.Facts("STD", "major"), false));
        Assert.False(s.Matches(F.Facts("POL", "minor"), false));
    }

    [Fact]
    public void Fast_track_selector_only_matches_fast_track_submissions()
    {
        var s = new Selector(FastTrack: true);
        Assert.True(s.Matches(F.Facts(), true));
        Assert.False(s.Matches(F.Facts(), false));
    }

    [Fact]
    public void Risk_range_needs_a_score()
    {
        var s = new Selector(RiskMin: 10);
        Assert.True(s.Matches(F.Facts(score: 12), false));
        Assert.False(s.Matches(F.Facts(score: 9), false));
        Assert.False(s.Matches(F.Facts(score: null), false));
    }

    [Fact]
    public void Risk_rating_reads_the_metadata_field() =>
        Assert.False(new Selector(RiskRatings: ["high"]).Matches(F.Facts(risk: "medium"), false));

    [Fact]
    public void More_specific_selectors_score_higher() =>
        Assert.True(new Selector(DocTypes: ["POL"], ChangeClasses: ["major"]).Specificity > new Selector(DocTypes: ["POL"]).Specificity);
}

public sealed class PlannerTests
{
    [Fact]
    public void Conditions_pick_their_lane_at_start()
    {
        var g = new WfGraph([F.Step("a"), F.Condition("c", new ConditionSpec("risk_rating", "eq", "high"), [F.Step("risk")], [F.Step("light")]), F.Step("z")]);
        var high = Planner.Plan(g, F.Facts(risk: "high"), null);
        Assert.Equal(["a", "risk", "z"], high.Stages.Select(s => s.NodeId));
        Assert.True(high.Conditions.Single().Outcome);
        Assert.Equal(1, high.Conditions.Single().BeforeStage);
        var low = Planner.Plan(g, F.Facts(risk: "low"), null);
        Assert.Equal(["a", "light", "z"], low.Stages.Select(s => s.NodeId));
    }

    [Fact]
    public void Fast_track_appends_the_executive_step()
    {
        var plan = Planner.Plan(new WfGraph([F.Step("a")]), F.Facts(), F.Step("fast_track_exec"));
        Assert.Equal(["a", "fast_track_exec"], plan.Stages.Select(s => s.NodeId));
    }

    [Fact]
    public void Parallel_block_becomes_one_stage_with_its_branches()
    {
        var plan = Planner.Plan(new WfGraph([F.Parallel("p", Rules.All, null, F.Step("b1"), F.Step("b2"))]), F.Facts(), null);
        var stage = Assert.Single(plan.Stages);
        Assert.Equal(NodeKinds.Parallel, stage.Kind);
        Assert.Equal(2, stage.Units.Count);
    }

    [Theory]
    [InlineData(Rules.Any, null, 3, 1)]
    [InlineData(Rules.All, null, 3, 3)]
    [InlineData(Rules.Quorum, 2, 3, 2)]
    [InlineData(Rules.Quorum, 5, 3, 3)]
    public void Approvals_needed_per_rule(string rule, int? quorum, int total, int expected) => Assert.Equal(expected, Planner.Needed(rule, quorum, total));

    [Theory]
    [InlineData("eq", "internal", true)]
    [InlineData("neq", "internal", false)]
    [InlineData("in", "public, internal", true)]
    public void Condition_operators(string op, string value, bool expected) =>
        Assert.Equal(expected, GraphRules.Evaluate(new ConditionSpec("classification", op, value), F.Facts(classification: "internal")));

    [Fact]
    public void Numeric_risk_comparisons()
    {
        Assert.True(GraphRules.Evaluate(new ConditionSpec("risk", "gte", "10"), F.Facts(score: 12)));
        Assert.False(GraphRules.Evaluate(new ConditionSpec("risk", "lte", "10"), F.Facts(score: 12)));
    }
}

public sealed class SlaMathTests
{
    // Saudi working week: Sunday to Thursday.
    private static bool Working(DateOnly d) => d.DayOfWeek is not (DayOfWeek.Friday or DayOfWeek.Saturday);
    private static readonly DateOnly Thu = new(2026, 12, 3);

    [Fact]
    public void Adding_working_days_skips_the_weekend() => Assert.Equal(new DateOnly(2026, 12, 6), SlaMath.AddWorkingDays(Thu, 1, Working));

    [Fact]
    public void Subtracting_working_days_skips_the_weekend() => Assert.Equal(Thu, SlaMath.AddWorkingDays(new DateOnly(2026, 12, 6), -1, Working));

    [Fact]
    public void Working_days_between_ignores_the_weekend() => Assert.Equal(1, SlaMath.WorkingDaysBetween(Thu, new DateOnly(2026, 12, 6), Working));

    [Fact]
    public void Next_working_day_from_friday_is_sunday() => Assert.Equal(new DateOnly(2026, 12, 6), SlaMath.NextWorkingDay(new DateOnly(2026, 12, 4), Working));

    [Fact]
    public void Due_is_the_end_of_the_day_in_tenant_time()
    {
        var riyadh = TimeZoneInfo.CreateCustomTimeZone("AST", TimeSpan.FromHours(3), "AST", "AST");
        var end = SlaMath.EndOfDay(Thu, riyadh);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 20, 59, 59, TimeSpan.Zero), end.ToUniversalTime());
    }

    [Fact]
    public void Milestones_are_reminders_then_escalations_every_n_days()
    {
        var m = SlaMath.Milestones(Thu, 2, 2, Working);
        Assert.Equal(["remind-3", "remind-0", "esc-1", "esc-2"], m.Select(x => x.Key));
        Assert.Equal(new DateOnly(2026, 11, 30), m[0].Day);
        Assert.Equal(Thu, m[1].Day);
        Assert.Equal(new DateOnly(2026, 12, 7), m[2].Day);
        Assert.Equal(new DateOnly(2026, 12, 9), m[3].Day);
        Assert.Equal(2, m[3].EscalationLevel);
    }

    [Fact]
    public void No_escalation_milestones_without_a_period() => Assert.Equal(2, SlaMath.Milestones(Thu, null, 3, Working).Count);
}
