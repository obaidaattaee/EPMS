using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Rev.Contracts;
using Epms.Modules.Rev.Domain;
using Epms.Modules.Rev.Infrastructure;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Rev.Application;

/// <summary>Reactions to other modules' events (§6 "Consumed"). All idempotent: a replayed event finds nothing left to do.</summary>
internal sealed class LifecycleEvents(RevDbContext db, IUnitOfWork uow, ScheduleService schedules, IVersionQueries versions, IDocumentCatalogue docs,
    IDocumentTypeCatalogue types, IDocumentLifecycle lifecycle, ITenantCalendar calendar, IClock clock, IAuditWriter audit, IOutbox outbox)
{
    /// <summary>A publish re-anchors the date. A Minor/Major outcome waiting for this publish completes; any other open cycle is superseded.</summary>
    public async Task OnPublishedAsync(VersionPublished evt, CancellationToken ct)
    {
        await calendar.GetAsync(ct);
        var v = await versions.GetAsync(evt.VersionId, ct);
        var anchor = v?.EffectiveDate ?? calendar.Today;
        await uow.ExecuteAsync(async c =>
        {
            var s = await schedules.AnchorAsync(evt.DocumentId, anchor, c);
            var open = await db.Cycles.FirstOrDefaultAsync(x => x.DocumentId == evt.DocumentId && x.Status == CycleStatuses.Open, c);
            if (open is null) return;
            if (open.PendingOutcome is Outcomes.Minor or Outcomes.Major || open.RevisionVersionId == evt.VersionId)
            {
                open.Status = CycleStatuses.Completed; open.Outcome = open.PendingOutcome ?? (evt.ChangeClass == "major" ? Outcomes.Major : Outcomes.Minor);
                open.PendingOutcome = null; open.CompletedAt = clock.UtcNow; open.DecidedAt ??= open.CompletedAt; open.Version++;
                outbox.Publish(new ReviewCompleted(evt.DocumentId, open.Id, open.Outcome, s?.NextReviewDate) { ActorId = open.DecidedBy ?? evt.ActorId });
            }
            else if (open.PendingOutcome is null) { open.Status = CycleStatuses.Cancelled; open.Version++; }
            await db.SaveChangesAsync(c);
            var d = await docs.GetAsync(evt.DocumentId, c);
            audit.Record("review.cycle_closed", "lib.document", d?.Code ?? evt.DocumentId.ToString(), new { cycle = open.Id }, new { status = open.Status, open.Outcome, next = s?.NextReviewDate });
        }, ct);
    }

    public async Task OnRetiredAsync(DocumentRetired evt, CancellationToken ct) =>
        await uow.ExecuteAsync(async c =>
        {
            foreach (var open in await db.Cycles.Where(x => x.DocumentId == evt.DocumentId && x.Status == CycleStatuses.Open).ToListAsync(c))
            {
                if (open.PendingOutcome == Outcomes.Retire && open.RetirementId == evt.RetirementId)
                {
                    open.Status = CycleStatuses.Completed; open.Outcome = Outcomes.Retire; open.PendingOutcome = null; open.CompletedAt = clock.UtcNow;
                    outbox.Publish(new ReviewCompleted(evt.DocumentId, open.Id, Outcomes.Retire, null) { ActorId = open.DecidedBy });
                }
                else open.Status = CycleStatuses.Cancelled;
                open.Version++;
            }
            await db.SaveChangesAsync(c);
            if (await db.Schedules.AsNoTracking().FirstOrDefaultAsync(s => s.DocumentId == evt.DocumentId, c) is { } s)
                await lifecycle.SetReviewScheduleAsync(evt.DocumentId, s.FrequencyMonths, null, c);
        }, ct);

    public async Task OnRetireUndoneAsync(RetireUndone evt, CancellationToken ct) =>
        await uow.ExecuteAsync(async c =>
        {
            var open = await db.Cycles.FirstOrDefaultAsync(x => x.DocumentId == evt.DocumentId && x.Status == CycleStatuses.Open
                && x.PendingOutcome == Outcomes.Retire && x.RetirementId == evt.RetirementId, c);
            if (open is null) return;
            ReviewService.Reopen(open);
            await db.SaveChangesAsync(c);
        }, ct);

    /// <summary>A type's default frequency changed: documents on the type default follow; overrides don't.</summary>
    public async Task OnTypeChangedAsync(DocumentTypeChanged evt, CancellationToken ct)
    {
        var type = await types.GetAsync(evt.Code, ct);
        if (type is null) return;
        var ofType = (await docs.GetManyAsync([.. await docs.ListIdsAsync(ct)], ct)).Where(d => d.TypeCode == evt.Code).Select(d => d.Id).ToList();
        var rows = await db.Schedules.AsNoTracking().Where(s => ofType.Contains(s.DocumentId) && s.FrequencySource == FrequencySources.TypeDefault
            && s.FrequencyMonths != type.ReviewMonths).ToListAsync(ct);
        foreach (var row in rows)
            await uow.ExecuteAsync(async c =>
            {
                var s = await db.Schedules.FirstAsync(x => x.DocumentId == row.DocumentId, c);
                await schedules.SetFrequencyAsync(s, type.ReviewMonths, FrequencySources.TypeDefault, null, c);
                var open = await db.Cycles.FirstOrDefaultAsync(x => x.DocumentId == s.DocumentId && x.Status == CycleStatuses.Open && x.PendingOutcome == null, c);
                if (open is not null && open.DueDate != s.NextReviewDate) { open.Status = CycleStatuses.Cancelled; open.Version++; await db.SaveChangesAsync(c); }
            }, ct);
    }
}

internal sealed class PublishedHandler(LifecycleEvents s) : IIntegrationEventHandler<VersionPublished>
{
    public Task HandleAsync(VersionPublished evt, CancellationToken ct) => s.OnPublishedAsync(evt, ct);
}

internal sealed class RetiredHandler(LifecycleEvents s) : IIntegrationEventHandler<DocumentRetired>
{
    public Task HandleAsync(DocumentRetired evt, CancellationToken ct) => s.OnRetiredAsync(evt, ct);
}

internal sealed class RetireUndoneHandler(LifecycleEvents s) : IIntegrationEventHandler<RetireUndone>
{
    public Task HandleAsync(RetireUndone evt, CancellationToken ct) => s.OnRetireUndoneAsync(evt, ct);
}

internal sealed class TypeChangedHandler(LifecycleEvents s) : IIntegrationEventHandler<DocumentTypeChanged>
{
    public Task HandleAsync(DocumentTypeChanged evt, CancellationToken ct) => s.OnTypeChangedAsync(evt, ct);
}

internal sealed class LeaverHandler(OwnershipService s) : IIntegrationEventHandler<UserDeactivated>
{
    // A suspension is temporary; only a deactivation is a leaver (D-M13-4).
    public Task HandleAsync(UserDeactivated evt, CancellationToken ct) =>
        evt.Status == "deactivated" ? s.OnOwnerGoneAsync(evt.UserId, TransferReasons.Leaver, ct) : Task.CompletedTask;
}

internal sealed class MoverHandler(OwnershipService s) : IIntegrationEventHandler<UserUpdated>
{
    public Task HandleAsync(UserUpdated evt, CancellationToken ct) =>
        evt.Fields.Contains("orgUnit") ? s.OnOwnerGoneAsync(evt.UserId, TransferReasons.Mover, ct) : Task.CompletedTask;
}
