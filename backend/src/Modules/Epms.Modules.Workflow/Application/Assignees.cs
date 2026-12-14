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
    private readonly Dictionary<string, IReadOnlyDictionary<Guid, IReadOnlySet<string>>> _approvers = [];
    private bool? _sodOn;

    public async Task<bool> SodOnAsync(CancellationToken ct) => _sodOn ??= await sod.PolicyEnabledAsync(ct);

    /// <summary>Active holders of the subject kind's approval permission (wf.review_approve, exc.approve) and their scopes (cached per scope).</summary>
    public async Task<IReadOnlyDictionary<Guid, IReadOnlySet<string>>> ApproversAsync(string subjectKind, CancellationToken ct)
    {
        var permission = WfPermissions.ApproveFor(subjectKind);
        if (!_approvers.TryGetValue(permission, out var found)) _approvers[permission] = found = await users.ScopesByPermissionAsync(permission, ct);
        return found;
    }

    /// <summary>Document approvers (wf.review_approve).</summary>
    public Task<IReadOnlyDictionary<Guid, IReadOnlySet<string>>> ApproversAsync(CancellationToken ct) => ApproversAsync(SubjectKinds.DocumentVersion, ct);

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
            case AssigneeTypes.Owner:
                return facts.OwnerId is { } owner && (await users.GetAsync(owner, ct)) is { Status: "active" } ? [owner] : [];
            default:
                return [];
        }
    }

    public async Task<Resolution> ResolveAsync(WfNode unit, SubjectFacts facts, IReadOnlyCollection<Guid> conflicted, Guid templateId, DateOnly today, CancellationToken ct)
    {
        var removed = new List<Guid>();
        var main = await FilterAsync(await PeopleOfAsync(unit.Assignee!, facts, ct), conflicted, templateId, today, removed, "node", facts.Kind, ct);
        if (main.Count > 0) return new Resolution(main, false, false, removed);
        if (unit.Fallback is { IsComplete: true } fb)
        {
            var viaFallback = await FilterAsync(await PeopleOfAsync(fb, facts, ct), conflicted, templateId, today, removed, "fallback", facts.Kind, ct);
            if (viaFallback.Count > 0) return new Resolution(viaFallback, true, false, removed);
        }
        // Nobody eligible: the people who configure documents get it to reassign (never an author or editor while SoD is on).
        var sodOn = await SodOnAsync(ct);
        var admins = (await users.ListByPermissionAsync(WfPermissions.ConfigDocuments, ct)).Select(u => u.Id)
            .Where(id => !sodOn || !conflicted.Contains(id)).Select(id => new ResolvedAssignee(id, null, "admin_fallback")).ToList();
        return new Resolution(admins, true, true, removed);
    }

    private async Task<List<ResolvedAssignee>> FilterAsync(IReadOnlyList<Guid> people, IReadOnlyCollection<Guid> conflicted, Guid templateId, DateOnly today,
        List<Guid> removed, string source, string subjectKind, CancellationToken ct)
    {
        var approvers = await ApproversAsync(subjectKind, ct);
        var sodOn = await SodOnAsync(ct);
        var delegations = (await ActiveDelegationsAsync(people, today, ct)).Select(d => new DelegationRule(d.FromUser, d.ToUser, d.TemplateIds)).ToList();
        return AssigneeFilter.Apply(people, conflicted, approvers.Keys.ToHashSet(), delegations, sodOn, templateId, source, removed);
    }

    public async Task<List<Delegation>> ActiveDelegationsAsync(IReadOnlyCollection<Guid> fromUsers, DateOnly day, CancellationToken ct)
    {
        if (fromUsers.Count == 0) return [];
        var ids = fromUsers.Distinct().ToList();
        return await db.Delegations.AsNoTracking().Where(d => ids.Contains(d.FromUser) && d.StartsOn <= day && d.EndsOn >= day).ToListAsync(ct);
    }

    /// <summary>A person who may take over a task (reassign, ad-hoc delegation): active, an approver, and not an author/editor while SoD is on.</summary>
    public async Task<bool> EligibleAsync(Guid userId, IReadOnlyCollection<Guid> conflicted, CancellationToken ct, string subjectKind = SubjectKinds.DocumentVersion)
    {
        if ((await users.GetAsync(userId, ct)) is not { Status: "active" }) return false;
        if (!(await ApproversAsync(subjectKind, ct)).ContainsKey(userId)) return false;
        return !(await SodOnAsync(ct) && conflicted.Contains(userId));
    }
}
