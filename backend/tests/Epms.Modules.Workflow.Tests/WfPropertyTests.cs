using Epms.Modules.Workflow.Application;
using Epms.Modules.Workflow.Contracts;
using Epms.Modules.Workflow.Domain;

namespace Epms.Modules.Workflow.Tests;

/// <summary>
/// Property checks (M08 §12) over many generated cases with fixed seeds, so a failure names the seed that reproduces it:
/// every valid graph routes to End when everyone approves and to Reject on any rejection, and no task ever goes to an author or editor
/// while the SoD policy is on.
/// </summary>
public sealed class WfPropertyTests
{
    private const int Cases = 400;
    private static readonly string[] Classes = ["major", "minor", "editorial"];
    private static readonly string[] Classifications = ["public", "internal", "confidential", "restricted"];
    private static readonly string[] Risks = ["low", "medium", "high"];

    /// <summary>A random graph that passes validation: steps, parallel blocks of 2–4 single-step branches, conditions with steps in their lanes.</summary>
    private static WfGraph RandomGraph(Random r)
    {
        var next = 0;
        string Id(string p) => $"{p}{++next}";
        WfNode Step() => F.Step(Id("s"), sla: r.Next(1, 10)) with { Rule = Rules.Values[r.Next(Rules.Values.Length)], QuorumN = r.Next(1, 3) };
        WfNode Parallel()
        {
            var branches = Enumerable.Range(0, r.Next(2, 5)).Select(_ => Step()).ToArray();
            var rule = Rules.Values[r.Next(Rules.Values.Length)];
            return F.Parallel(Id("p"), rule, rule == Rules.Quorum ? r.Next(1, branches.Length + 1) : null, branches);
        }
        WfNode Condition(int depth)
        {
            var c = r.Next(3) switch
            {
                0 => new ConditionSpec("classification", "eq", Classifications[r.Next(Classifications.Length)]),
                1 => new ConditionSpec("change_class", "neq", Classes[r.Next(Classes.Length)]),
                _ => new ConditionSpec("risk_rating", "eq", Risks[r.Next(Risks.Length)]),
            };
            return F.Condition(Id("c"), c, Lane(depth + 1, 0), Lane(depth + 1, 0));
        }
        WfNode[] Lane(int depth, int min) => Enumerable.Range(0, r.Next(min, 4)).Select(_ => r.Next(10) switch
        {
            < 6 => Step(),
            < 8 => Parallel(),
            _ => depth < 2 ? Condition(depth) : Step(),
        }).ToArray();

        var nodes = Lane(0, 1).ToList();
        if (!nodes.Any(n => n.Kind != NodeKinds.Condition)) nodes.Add(Step()); // at least one step outside conditions
        return new WfGraph(nodes);
    }

    private static SubjectFacts RandomFacts(Random r) =>
        F.Facts(cls: Classes[r.Next(Classes.Length)], classification: Classifications[r.Next(Classifications.Length)], risk: Risks[r.Next(Risks.Length)]);

    /// <summary>Runs a plan the way the engine does: units finish when enough distinct people approve, stages by their rule; any reject ends it.</summary>
    private static string Run(RoutePlan plan, Random r, double rejectChance)
    {
        foreach (var stage in plan.Stages)
        {
            var unitsDone = 0;
            foreach (var unit in stage.Units)
            {
                var people = r.Next(1, 4);
                var (rule, quorum) = stage.Kind == NodeKinds.Parallel ? (unit.Rule, unit.QuorumN) : (stage.Rule, stage.QuorumN);
                var needed = Planner.Needed(rule, quorum, people);
                Assert.InRange(needed, 1, people);
                var approvals = 0;
                for (var i = 0; i < people && approvals < needed; i++)
                {
                    if (r.NextDouble() < rejectChance) return "rejected";
                    approvals++;
                }
                Assert.Equal(needed, approvals);
                unitsDone++;
            }
            var stageNeeded = stage.Kind == NodeKinds.Parallel ? Planner.Needed(stage.Rule, stage.QuorumN, stage.Units.Count) : stage.Units.Count;
            Assert.InRange(stageNeeded, 1, stage.Units.Count);
            Assert.True(unitsDone >= stageNeeded);
        }
        return "approved";
    }

    [Fact]
    public void Every_valid_graph_reaches_End_when_all_approve_and_Reject_on_any_rejection()
    {
        for (var seed = 1; seed <= Cases; seed++)
        {
            var r = new Random(seed);
            var g = RandomGraph(r);
            Assert.True(GraphRules.Validate(g, F.MetadataKeys).Count == 0, $"seed {seed}: {string.Join(", ", GraphRules.Validate(g, F.MetadataKeys).Select(e => $"{e.NodeId}:{e.Code}"))}");
            var plan = Planner.Plan(g, RandomFacts(r), r.Next(4) == 0 ? F.Step("fast_track_exec") : null);

            Assert.All(plan.Stages, s =>
            {
                Assert.NotEmpty(s.Units);
                Assert.All(s.Units, u => Assert.True(u.Kind == NodeKinds.Step && u.Assignee is { IsComplete: true }, $"seed {seed}: unit {u.Id}"));
            });
            Assert.Equal("approved", Run(plan, r, rejectChance: 0));
            if (plan.Stages.Count > 0) Assert.Equal("rejected", Run(plan, r, rejectChance: 1));
        }
    }

    [Fact]
    public void No_task_ever_goes_to_an_author_or_editor_while_SoD_is_on()
    {
        var everyone = Enumerable.Range(0, 12).Select(_ => Guid.NewGuid()).ToArray();
        for (var seed = 1; seed <= Cases; seed++)
        {
            var r = new Random(seed);
            Guid Pick() => everyone[r.Next(everyone.Length)];
            var people = Enumerable.Range(0, r.Next(0, 6)).Select(_ => Pick()).ToList();
            var conflicted = Enumerable.Range(0, r.Next(1, 4)).Select(_ => Pick()).ToHashSet();
            var approvers = everyone.Where(_ => r.Next(4) > 0).ToHashSet();
            var template = Guid.NewGuid();
            var delegations = people.Distinct().Where(_ => r.Next(3) == 0)
                .Select(p => new DelegationRule(p, Pick(), r.Next(2) == 0 ? null : [r.Next(2) == 0 ? template : Guid.NewGuid()])).ToList();
            var removed = new List<Guid>();

            var on = AssigneeFilter.Apply(people, conflicted, approvers, delegations, sodOn: true, template, "node", removed);
            Assert.All(on, a =>
            {
                Assert.DoesNotContain(a.UserId, conflicted);
                Assert.Contains(a.UserId, approvers);
            });
            Assert.Equal(on.Count, on.Select(a => a.UserId).Distinct().Count());
            Assert.All(on.Where(a => a.DelegatedFrom is not null), a => Assert.Equal("delegation", a.Source));

            // Policy off: the same people may stay (flagged at decision time), and still only approvers.
            var off = AssigneeFilter.Apply(people, conflicted, approvers, delegations, sodOn: false, template, "node", []);
            Assert.All(off, a => Assert.Contains(a.UserId, approvers));
        }
    }
}
