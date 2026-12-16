using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Pub.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Pub.Application;

/// <summary>
/// Dynamic audiences (PUB-03): a person who now matches a published, dynamic publication joins its audience; one who no longer matches leaves it.
/// Each change is a member row (reason joiner / mover / leaver) and a Pub.AudienceMembershipChanged event for M10.
/// </summary>
internal sealed class DynamicAudience(PubDbContext db, IUnitOfWork uow, AudienceService audience, IOutbox outbox, IClock clock, IUserDirectory users,
    IDocumentLifecycle docLifecycle)
{
    public async Task ReevaluateAsync(IReadOnlyCollection<Guid> userIds, string addReason, string removeReason, CancellationToken ct)
    {
        var live = await db.Publications.AsNoTracking().Where(p => p.Status == PublicationStatuses.Published && !p.Materialising)
            .Join(db.AudienceRules.AsNoTracking().Where(r => r.Dynamic), p => p.AudienceRuleId, r => r.Id, (p, r) => new { p.Id, p.DocumentId, r.Rules })
            .ToListAsync(ct);
        if (live.Count == 0 || userIds.Count == 0) return;
        var people = (await users.PeopleAsync(userIds, ct)).ToDictionary(p => p.Id);
        await uow.ExecuteAsync(async c =>
        {
            var now = clock.UtcNow;
            foreach (var p in live)
            {
                var lines = AudienceJson.Read(p.Rules);
                var open = (await db.Members.Where(m => m.PublicationId == p.Id && m.RemovedAt == null && userIds.Contains(m.UserId)).ToListAsync(c))
                    .ToDictionary(m => m.UserId);
                var added = new List<Guid>();
                var removed = new List<Guid>();
                foreach (var id in userIds.Distinct())
                {
                    var inside = people.ContainsKey(id) && await audience.ContainsAsync(lines, id, c);
                    if (inside && !open.ContainsKey(id))
                    {
                        db.Members.Add(new Domain.AudienceMember { PublicationId = p.Id, UserId = id, AddedAt = now, Reason = addReason });
                        added.Add(id);
                    }
                    else if (!inside && open.TryGetValue(id, out var m))
                    {
                        m.RemovedAt = now; m.RemovedReason = people.ContainsKey(id) ? removeReason : "leaver";
                        removed.Add(id);
                    }
                }
                if (added.Count + removed.Count == 0) continue;
                await db.SaveChangesAsync(c);
                outbox.Publish(new AudienceMembershipChanged(p.Id, added, removed, added.Count > 0 ? addReason : removeReason));
                if (added.Concat(removed).Any(id => !people.TryGetValue(id, out var x) || x.IsExternal))
                {
                    // External access follows the audience (PUB-06).
                    var memberIds = await db.Members.Where(m => m.PublicationId == p.Id && m.RemovedAt == null).Select(m => m.UserId).ToListAsync(c);
                    var externals = (await users.PeopleAsync(memberIds, c)).Where(x => x.IsExternal).Select(x => x.Id).ToList();
                    await docLifecycle.SetExternalAudienceAsync(p.DocumentId, externals, c);
                }
            }
        }, ct);
    }
}

internal sealed class JoinerHandler(DynamicAudience dyn) : IIntegrationEventHandler<UserProvisioned>
{
    public Task HandleAsync(UserProvisioned evt, CancellationToken ct) => dyn.ReevaluateAsync([evt.UserId], "joiner", "mover", ct);
}

internal sealed class ReactivatedHandler(DynamicAudience dyn) : IIntegrationEventHandler<UserReactivated>
{
    public Task HandleAsync(UserReactivated evt, CancellationToken ct) => dyn.ReevaluateAsync([evt.UserId], "joiner", "mover", ct);
}

/// <summary>Unit, job title, location, employment type or roles changed: the person may join some audiences and leave others.</summary>
internal sealed class MoverHandler(DynamicAudience dyn) : IIntegrationEventHandler<UserUpdated>
{
    private static readonly string[] Ignored = ["preferences", "mfa"];
    public Task HandleAsync(UserUpdated evt, CancellationToken ct) =>
        evt.Fields.All(f => Ignored.Contains(f)) ? Task.CompletedTask : dyn.ReevaluateAsync([evt.UserId], "mover", "mover", ct);
}

internal sealed class LeaverHandler(DynamicAudience dyn) : IIntegrationEventHandler<UserDeactivated>
{
    public Task HandleAsync(UserDeactivated evt, CancellationToken ct) => dyn.ReevaluateAsync([evt.UserId], "joiner", "leaver", ct);
}

internal sealed class GroupMembershipHandler(DynamicAudience dyn) : IIntegrationEventHandler<OrgMembershipChanged>
{
    public Task HandleAsync(OrgMembershipChanged evt, CancellationToken ct) =>
        dyn.ReevaluateAsync(evt.Added.Concat(evt.Removed).Distinct().ToList(), "rule_change", "rule_change", ct);
}

/// <summary>
/// G-M09-5: a unit moved under another parent (or was deactivated or restored). Rules on a unit include its sub-units, so everyone in the
/// unit's subtree may now match other publications: they are re-evaluated like movers. Renames and head changes change nobody's audience.
/// </summary>
internal sealed class OrgUnitMovedHandler(DynamicAudience dyn, IOrgDirectory org, IUserDirectory users) : IIntegrationEventHandler<OrgUnitChanged>
{
    private static readonly string[] Relevant = ["moved", "deactivated", "activated", "restored", "deleted"];

    public async Task HandleAsync(OrgUnitChanged evt, CancellationToken ct)
    {
        if (!Relevant.Contains(evt.Change)) return;
        var codes = (await org.DescendantsAsync(evt.Code, ct)).Select(u => u.Code).Append(evt.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var people = (await users.PeopleAsync(null, ct)).Where(p => p.OrgUnitCode is { } c && codes.Contains(c)).Select(p => p.Id).ToList();
        if (people.Count > 0) await dyn.ReevaluateAsync(people, "mover", "mover", ct);
    }
}
