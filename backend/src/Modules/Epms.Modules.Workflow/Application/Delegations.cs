using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Workflow.Contracts;
using Epms.Modules.Workflow.Domain;
using Epms.Modules.Workflow.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Workflow.Application;

public sealed record DelegationRequest(Guid? FromUserId, Guid ToUserId, DateOnly StartsOn, DateOnly EndsOn, List<Guid>? TemplateIds, string? Note);
public sealed record DelegationView(Guid Id, Person? From, Person? To, DateOnly StartsOn, DateOnly EndsOn, IReadOnlyList<Guid>? TemplateIds, string? Note,
    bool Active, DateTimeOffset CreatedAt);

/// <summary>Standing delegations for a date range (IAM-08). Own delegations for everyone; anyone's with config.org. Overlaps are refused.</summary>
internal sealed class DelegationService(WfDbContext db, IUnitOfWork uow, ICurrentUser me, IPermissionService permissions, IUserDirectory users, IAuditWriter audit,
    IClock clock, ITenantCalendarAccessor today, AssigneeResolver resolver)
{
    private Guid Me() => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");
    private bool Admin => permissions.Has(WfPermissions.ConfigOrg);

    public async Task<IReadOnlyList<DelegationView>> ListAsync(Guid? userId, CancellationToken ct)
    {
        var who = userId ?? Me();
        if (who != Me() && !Admin) throw new ForbiddenException();
        var list = await db.Delegations.AsNoTracking().Where(d => d.FromUser == who || d.ToUser == who).OrderByDescending(d => d.StartsOn).ToListAsync(ct);
        var people = (await users.GetManyAsync(list.SelectMany(d => new[] { d.FromUser, d.ToUser }).Distinct().ToList(), ct)).ToDictionary(u => u.Id);
        var day = await today.TodayAsync(ct);
        return list.Select(d => new DelegationView(d.Id, InboxService.ToPerson(people.GetValueOrDefault(d.FromUser)), InboxService.ToPerson(people.GetValueOrDefault(d.ToUser)),
            d.StartsOn, d.EndsOn, d.TemplateIds, d.Note, d.StartsOn <= day && d.EndsOn >= day, d.CreatedAt)).ToList();
    }

    public async Task<DelegationView> CreateAsync(DelegationRequest r, CancellationToken ct)
    {
        var actor = Me();
        var from = r.FromUserId ?? actor;
        if (from != actor && !Admin) throw new ForbiddenException();
        if (r.EndsOn < r.StartsOn) throw new EpmsProblemException(422, "invalid_range");
        if (r.EndsOn < await today.TodayAsync(ct)) throw new EpmsProblemException(422, "range_in_past");
        if (r.ToUserId == from || !await resolver.EligibleAsync(r.ToUserId, [], ct)) throw new EpmsProblemException(422, "delegate_ineligible");
        var id = await uow.ExecuteAsync(async c =>
        {
            if (await db.Delegations.AnyAsync(d => d.FromUser == from && d.StartsOn <= r.EndsOn && d.EndsOn >= r.StartsOn, c))
                throw new EpmsProblemException(409, "delegation_overlap");
            var d = new Delegation
            {
                Id = Guid.CreateVersion7(), FromUser = from, ToUser = r.ToUserId, StartsOn = r.StartsOn, EndsOn = r.EndsOn,
                TemplateIds = r.TemplateIds is { Count: > 0 } t ? t.Distinct().ToArray() : null, Note = string.IsNullOrWhiteSpace(r.Note) ? null : r.Note.Trim(),
                CreatedBy = actor, CreatedAt = clock.UtcNow,
            };
            db.Delegations.Add(d);
            audit.Record("wf.delegation.created", "wf.delegation", d.Id.ToString(), null, new { from, to = d.ToUser, d.StartsOn, d.EndsOn, templates = d.TemplateIds?.Length });
            return d.Id;
        }, ct);
        return (await ListAsync(from, ct)).First(d => d.Id == id);
    }

    public Task DeleteAsync(Guid id, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        var d = await db.Delegations.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("delegation_not_found");
        if (d.FromUser != Me() && !Admin) throw new NotFoundException("delegation_not_found");
        db.Delegations.Remove(d);
        audit.Record("wf.delegation.deleted", "wf.delegation", d.Id.ToString(), new { d.FromUser, d.ToUser, d.StartsOn, d.EndsOn });
    }, ct);
}

/// <summary>Tenant "today" with the calendar cache warmed (async), for services that only need the date.</summary>
internal interface ITenantCalendarAccessor
{
    Task<DateOnly> TodayAsync(CancellationToken ct);
}

internal sealed class TenantCalendarAccessor(Adm.Contracts.ITenantCalendar calendar) : ITenantCalendarAccessor
{
    public async Task<DateOnly> TodayAsync(CancellationToken ct)
    {
        await calendar.GetAsync(ct);
        return calendar.Today;
    }
}
