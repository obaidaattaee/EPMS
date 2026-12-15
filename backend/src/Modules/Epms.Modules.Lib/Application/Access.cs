using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Lib.Domain;
using Epms.Modules.Lib.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Lib.Application;

/// <summary>Builds the <see cref="Viewer"/> (permissions, external flag, groups) for the current user or any user of the tenant.</summary>
internal sealed class ViewerService(ICurrentUser me, IPrincipalResolver principals, IOrgDirectory org, IElevatedAccessService elevated)
{
    private Viewer? _current;
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    public Guid? CurrentUserId => Guid.TryParse(me.UserId, out var id) ? id : null;

    public async Task<Viewer> CurrentAsync(CancellationToken ct)
    {
        if (_current is not null) return _current;
        var uid = CurrentUserId ?? throw new EpmsProblemException(401, "unauthenticated");
        var groups = (await org.GroupsOfUserAsync(uid, ct)).Select(g => g.Id).ToList();
        return _current = new Viewer(uid, me.IsExternal, Scopes(me.Permissions, LibPermissions.ViewPublished),
            Scopes(me.Permissions, LibPermissions.ViewDrafts), groups, await elevated.ActiveGrantsAsync(uid, ct));
    }

    public async Task<Viewer?> ForUserAsync(Guid userId, CancellationToken ct)
    {
        if (userId == CurrentUserId) return await CurrentAsync(ct);
        var p = await principals.ResolveAsync(new PrincipalRef(PrincipalRefKind.UserId, userId.ToString()), ct);
        if (p is null || p.Status != "active") return null;
        var groups = (await org.GroupsOfUserAsync(userId, ct)).Select(g => g.Id).ToList();
        return new Viewer(userId, p.IsExternal, Scopes(p.Permissions, LibPermissions.ViewPublished), Scopes(p.Permissions, LibPermissions.ViewDrafts), groups,
            await elevated.ActiveGrantsAsync(userId, ct));
    }

    /// <summary>Viewers of many users at once (active users only): one principal batch and one group batch. Elevated grants (IAM-06) are
    /// personal read grants and are not applied to fan-out (notifications go to the audience the document already has).</summary>
    public async Task<IReadOnlyList<Viewer>> ForUsersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var principalsById = await principals.ResolveManyAsync(userIds, ct);
        var active = principalsById.Where(kv => kv.Value.Status == "active").ToList();
        var groups = await org.GroupIdsOfUsersAsync(active.Select(kv => kv.Key).ToList(), ct);
        return active.Select(kv => new Viewer(kv.Key, kv.Value.IsExternal, Scopes(kv.Value.Permissions, LibPermissions.ViewPublished),
            Scopes(kv.Value.Permissions, LibPermissions.ViewDrafts), groups.TryGetValue(kv.Key, out var g) ? g.ToList() : [])).ToList();
    }

    private static IReadOnlySet<string> Scopes(IReadOnlyDictionary<string, IReadOnlySet<string>> perms, string key) =>
        perms.TryGetValue(key, out var s) ? s : None;
}

internal static class Facts
{
    public static DocFacts Of(Document d) =>
        new(d.Status, d.Classification, d.OwnerId, d.Acl, d.ReviewerIds, d.DepartmentCode, d.AttestationRequired, d.Id);
}

/// <summary>IDocumentVisibility over the single rule in <see cref="VisibilityRule"/>.</summary>
internal sealed class DocumentVisibility(LibDbContext db, ViewerService viewers, IPermissionService permissions, IDocumentIndexer indexer,
    Kernel.Audit.IAuditWriter audit, Kernel.Time.IClock clock, Kernel.Data.IUnitOfWork uow) : IDocumentVisibility
{
    public async Task<DocRule> BuildFilterAsync(Guid? userId, CancellationToken ct)
    {
        var viewer = userId is { } u ? await viewers.ForUserAsync(u, ct) : await viewers.CurrentAsync(ct);
        return viewer is null ? DocRule.False : VisibilityRule.For(viewer);
    }

    public async Task<bool> CanSeeAsync(Guid userId, Guid documentId, CancellationToken ct)
    {
        var d = await db.Documents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == documentId, ct);
        if (d is null) return false;
        var viewer = await viewers.ForUserAsync(userId, ct);
        return viewer is not null && RuleCompiler.Evaluate(VisibilityRule.For(viewer), Facts.Of(d));
    }

    public async Task<IReadOnlySet<Guid>> WhoCanSeeAsync(Guid documentId, IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var d = await db.Documents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == documentId, ct);
        if (d is null || userIds.Count == 0) return new HashSet<Guid>();
        var facts = Facts.Of(d);
        return (await viewers.ForUsersAsync(userIds, ct)).Where(v => RuleCompiler.Evaluate(VisibilityRule.For(v), facts)).Select(v => v.UserId).ToHashSet();
    }

    public async Task SetRestrictedAssignmentAsync(Guid documentId, IReadOnlyCollection<Guid> userIds, IReadOnlyCollection<Guid> groupIds, CancellationToken ct)
    {
        await uow.ExecuteAsync(async c =>
        {
            var d = await db.Documents.FirstOrDefaultAsync(x => x.Id == documentId, c) ?? throw new NotFoundException();
            var mine = viewers.CurrentUserId == d.OwnerId;
            if (!(mine && permissions.Has(LibPermissions.Edit)) && !permissions.Has(LibPermissions.PublishRetire))
                throw new EpmsProblemException(403, "forbidden");
            if (d.Classification == Classifications.Restricted && userIds.Count + groupIds.Count == 0)
                throw new EpmsProblemException(422, "restricted_needs_assignment");
            await Assignments.ReplaceAsync(db, d, userIds, groupIds, viewers.CurrentUserId, clock.UtcNow, c);
            d.Version++; d.UpdatedAt = clock.UtcNow;
            audit.Record("lib.document.assignment_changed", "lib.document", d.Code, after: new { users = userIds, groups = groupIds });
        }, ct);
        await indexer.ReindexAsync(documentId, ct);
    }
}

internal static class Assignments
{
    /// <summary>Replaces a document's explicit assignment and keeps its ACL column in step.</summary>
    public static async Task ReplaceAsync(LibDbContext db, Document d, IReadOnlyCollection<Guid> userIds, IReadOnlyCollection<Guid> groupIds,
        Guid? by, DateTimeOffset now, CancellationToken ct)
    {
        var existing = await db.Assignments.Where(a => a.DocumentId == d.Id).ToListAsync(ct);
        db.Assignments.RemoveRange(existing);
        foreach (var u in userIds.Distinct())
            db.Assignments.Add(new RestrictedAssignment { DocumentId = d.Id, PrincipalType = "user", PrincipalId = u, AddedBy = by, AddedAt = now });
        foreach (var g in groupIds.Distinct())
            db.Assignments.Add(new RestrictedAssignment { DocumentId = d.Id, PrincipalType = "group", PrincipalId = g, AddedBy = by, AddedAt = now });
        // Publication audience entries (aud:, M09) are kept: they are maintained apart from the explicit assignment.
        d.Acl = [.. userIds.Distinct().Select(u => $"user:{u}"), .. groupIds.Distinct().Select(g => $"group:{g}"), .. d.Acl.Where(a => a.StartsWith("aud:"))];
    }
}

/// <summary>
/// The provisional "applicable to me" rule (M03 §5.4) until M09 registers its audience rule: published documents that need
/// attestation (also while under revision: the published version stays in force), or whose department is the user's org unit
/// or one of its ancestors.
/// </summary>
internal sealed class DefaultApplicabilityRule(IUserDirectory users, IOrgDirectory org, LibDbContext db, IEnumerable<IAudienceMembership> audiences,
    IEnumerable<IAssignedDocuments> assigned) : IApplicabilityRule
{
    public async Task<DocRule> BuildFilterAsync(Guid userId, CancellationToken ct)
    {
        var rule = await AudienceRuleAsync(userId, ct);
        // M12: a document with an attestation request for me applies to me, whatever the audience says now.
        if (assigned.FirstOrDefault() is { } a && await a.ForUserAsync(userId, ct) is { Count: > 0 } ids)
            rule = DocRule.Any(rule, DocRule.In(RuleFields.Id, [.. ids.Select(i => i.ToString())]));
        return rule;
    }

    private async Task<DocRule> AudienceRuleAsync(Guid userId, CancellationToken ct)
    {
        var provisional = await ProvisionalAsync(userId, ct);
        if (audiences.FirstOrDefault() is not { } audience) return provisional;
        // M09: a document published through a publication applies to its audience; the rest keep the provisional rule.
        var view = await audience.ForUserAsync(userId, ct);
        return DocRule.Any(
            DocRule.In(RuleFields.Id, [.. view.MemberDocumentIds.Select(i => i.ToString())]),
            DocRule.All(DocRule.Not(DocRule.In(RuleFields.Id, [.. view.GovernedDocumentIds.Select(i => i.ToString())])), provisional));
    }

    private async Task<DocRule> ProvisionalAsync(Guid userId, CancellationToken ct)
    {
        var user = await users.GetAsync(userId, ct);
        var units = new List<string>();
        if (user?.OrgUnitCode is { } code)
        {
            units.Add(code);
            units.AddRange((await org.AncestorsAsync(code, ct)).Select(a => a.Code));
        }
        return DocRule.Any(
            DocRule.All(DocRule.In(RuleFields.Attestation, "true"), DocRule.In(RuleFields.Status, DocumentStatuses.Published, DocumentStatuses.UnderRevision)),
            DocRule.In(RuleFields.Department, [.. units]));
    }

    public async Task<bool> IsApplicableAsync(Guid userId, Guid documentId, CancellationToken ct)
    {
        var d = await db.Documents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == documentId, ct);
        return d is not null && RuleCompiler.Evaluate(await BuildFilterAsync(userId, ct), Facts.Of(d));
    }
}
