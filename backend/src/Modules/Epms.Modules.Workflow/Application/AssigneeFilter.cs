namespace Epms.Modules.Workflow.Application;

/// <summary>A standing delegation as the filter sees it (empty template list = every workflow).</summary>
public sealed record DelegationRule(Guid FromUser, Guid ToUser, IReadOnlyList<Guid>? TemplateIds);

/// <summary>
/// The pure part of assignee resolution (WF-09, BR-02): a standing delegation moves the task when the delegate may decide it, then authors and
/// editors are removed while the SoD policy is on, then only holders of <c>wf.review_approve</c> are kept, each person once.
/// </summary>
public static class AssigneeFilter
{
    public static List<ResolvedAssignee> Apply(IReadOnlyList<Guid> people, IReadOnlyCollection<Guid> conflicted, IReadOnlySet<Guid> approvers,
        IReadOnlyList<DelegationRule> delegations, bool sodOn, Guid templateId, string source, List<Guid> removed)
    {
        var result = new List<ResolvedAssignee>();
        foreach (var p in people.Distinct())
        {
            var target = p;
            Guid? from = null;
            // A standing delegation moves the task, unless the delegate may not decide it (not an approver, or an author/editor under SoD).
            if (delegations.FirstOrDefault(d => d.FromUser == p && (d.TemplateIds is not { Count: > 0 } ids || ids.Contains(templateId))) is { } dlg
                && approvers.Contains(dlg.ToUser) && !(sodOn && conflicted.Contains(dlg.ToUser)))
            {
                target = dlg.ToUser; from = p;
            }
            if (sodOn && conflicted.Contains(target)) { removed.Add(target); continue; }
            if (!approvers.Contains(target)) continue;
            if (result.Any(r => r.UserId == target)) continue;
            result.Add(new ResolvedAssignee(target, from, from is null ? source : "delegation"));
        }
        return result;
    }
}
