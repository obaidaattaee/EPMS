using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Workflow.Contracts;
using Epms.Modules.Workflow.Domain;
using Epms.Modules.Workflow.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Workflow.Application;

public sealed record ResolvedAssignee(Guid UserId, Guid? DelegatedFrom, string Source);

/// <summary>Who ended up with a step, and why (simulate and the tracker show the source).</summary>
public sealed record Resolution(IReadOnlyList<ResolvedAssignee> Assignees, bool UsedFallback, bool Unassignable, IReadOnlyList<Guid> RemovedBySod);

/// <summary>
/// Assignee resolution at step start (M08 §5): spec → people (user, role holders, unit head, group members) → active delegations → SoD filter
/// (author ∪ editors, while the tenant policy is on) → keep holders of <c>wf.review_approve</c>. Empty → the node's fallback (same filters),
/// else the people who configure documents (<c>config.documents</c>), flagged unassignable.
/// </summary>
internal sealed class AssigneeResolver(WfDbContext db, IUserDirectory users, IOrgDirectory org, ISeparationOfDuties sod)
{
    private IReadOnlyDictionary<Guid, IReadOnlySet<string>>? _approvers;
    private bool? _sodOn;

    public async Task<bool> SodOnAsync(CancellationToken ct) => _sodOn ??= await sod.PolicyEnabledAsync(ct);

    /// <summary>Active holders of wf.review_approve and their scopes (cached per scope).</summary>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlySet<string>>> ApproversAsync(CancellationToken ct) =>
        _approvers ??= await users.ScopesByPermissionAsync(WfPermissions.ReviewApprove, ct);

    public async Task<IReadOnlyList<Guid>> PeopleOfAsync(AssigneeSpec spec, SubjectFacts facts, CancellationToken ct)
    {
        switch (spec.Type)
        {
            case AssigneeTypes.User when spec.UserId is { } u:
                return (await users.GetAsync(u, ct)) is { Status: "active" } ? [u] : [];
            case AssigneeTypes.Role when spec.RoleId is { } r:
                var holders = await users.ListByRoleAsync(r, ct);
                return holders.Select(h => h.Id).ToList();
            case AssigneeTypes.Head:
                var unit = spec.Unit switch
                {
                    "document" => facts.DepartmentCode,
                    "owner" => facts.OwnerUnitCode ?? (facts.OwnerId is { } o ? (await users.GetAsync(o, ct))?.OrgUnitCode : null),
                    var code => code,
                };
                if (string.IsNullOrWhiteSpace(unit)) return [];
                return await org.HeadOfUnitAsync(unit, ct) is { } head ? [head] : [];
            case AssigneeTypes.Group when spec.GroupId is { } g:
                return await org.GroupMembersAsync(g, ct);
            default:
                return [];
        }
    }

    public async Task<Resolution> ResolveAsync(WfNode unit, SubjectFacts facts, IReadOnlyCollection<Guid> conflicted, Guid templateId, DateOnly today, CancellationToken ct)
    {
        var removed = new List<Guid>();
        var main = await FilterAsync(await PeopleOfAsync(unit.Assignee!, facts, ct), conflicted, templateId, today, removed, "node", ct);
        if (main.Count > 0) return new Resolution(main, false, false, removed);
        if (unit.Fallback is { IsComplete: true } fb)
        {
            var viaFallback = await FilterAsync(await PeopleOfAsync(fb, facts, ct), conflicted, templateId, today, removed, "fallback", ct);
            if (viaFallback.Count > 0) return new Resolution(viaFallback, true, false, removed);
        }
        // Nobody eligible: the people who configure documents get it to reassign (never an author or editor while SoD is on).
        var sodOn = await SodOnAsync(ct);
        var admins = (await users.ListByPermissionAsync(WfPermissions.ConfigDocuments, ct)).Select(u => u.Id)
            .Where(id => !sodOn || !conflicted.Contains(id)).Select(id => new ResolvedAssignee(id, null, "admin_fallback")).ToList();
        return new Resolution(admins, true, true, removed);
    }

    private async Task<List<ResolvedAssignee>> FilterAsync(IReadOnlyList<Guid> people, IReadOnlyCollection<Guid> conflicted, Guid templateId, DateOnly today,
        List<Guid> removed, string source, CancellationToken ct)
    {
        var approvers = await ApproversAsync(ct);
        var sodOn = await SodOnAsync(ct);
        var delegations = await ActiveDelegationsAsync(people, today, ct);
        var result = new List<ResolvedAssignee>();
        foreach (var p in people.Distinct())
        {
            var target = p;
            Guid? from = null;
            // A standing delegation moves the task, unless the delegate may not decide it (not an approver, or an author/editor under SoD).
            if (delegations.FirstOrDefault(d => d.FromUser == p && (d.TemplateIds is not { Length: > 0 } ids || ids.Contains(templateId))) is { } dlg
                && approvers.ContainsKey(dlg.ToUser) && !(sodOn && conflicted.Contains(dlg.ToUser)))
            {
                target = dlg.ToUser; from = p;
            }
            if (sodOn && conflicted.Contains(target)) { removed.Add(target); continue; }
            if (!approvers.ContainsKey(target)) continue;
            if (result.Any(r => r.UserId == target)) continue;
            result.Add(new ResolvedAssignee(target, from, from is null ? source : "delegation"));
        }
        return result;
    }

    public async Task<List<Delegation>> ActiveDelegationsAsync(IReadOnlyCollection<Guid> fromUsers, DateOnly day, CancellationToken ct)
    {
        if (fromUsers.Count == 0) return [];
        var ids = fromUsers.Distinct().ToList();
        return await db.Delegations.AsNoTracking().Where(d => ids.Contains(d.FromUser) && d.StartsOn <= day && d.EndsOn >= day).ToListAsync(ct);
    }

    /// <summary>A person who may take over a task (reassign, ad-hoc delegation): active, an approver, and not an author/editor while SoD is on.</summary>
    public async Task<bool> EligibleAsync(Guid userId, IReadOnlyCollection<Guid> conflicted, CancellationToken ct)
    {
        if ((await users.GetAsync(userId, ct)) is not { Status: "active" }) return false;
        if (!(await ApproversAsync(ct)).ContainsKey(userId)) return false;
        return !(await SodOnAsync(ct) && conflicted.Contains(userId));
    }
}
