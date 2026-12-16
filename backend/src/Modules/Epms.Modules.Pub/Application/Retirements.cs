using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Notifications;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Pub.Domain;
using Epms.Modules.Pub.Infrastructure;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Pub.Application;

/// <summary>Raises the M09 notifications (M07 catalogue: document.published, document.retired). Titles and links only (NTF-04).</summary>
internal sealed class PubNotifier(INotifier notifier, IUserDirectory users)
{
    public async Task PublishedAsync(DocumentInfo d, Publication p, IReadOnlyCollection<Guid> members, CancellationToken ct)
    {
        if (members.Count == 0) return;
        await notifier.RaiseAsync(new NotificationRequest("document.published", members.ToList(), new NotificationObject("document", d.Code),
            new Dictionary<string, string> { ["version"] = p.VersionLabel }, $"pub:{p.Id:N}:published"), ct);
    }

    /// <summary>The owner and everyone who may publish and retire.</summary>
    public async Task RetiredAsync(DocumentInfo d, Retirement r, string? versionLabel, CancellationToken ct)
    {
        var recipients = (await users.ListByPermissionAsync(PubPermissions.PublishRetire, ct)).Select(u => u.Id).Append(d.OwnerId).Distinct().ToList();
        await notifier.RaiseAsync(new NotificationRequest("document.retired", recipients, new NotificationObject("document", d.Code),
            new Dictionary<string, string> { ["version"] = versionLabel ?? "" }, $"pub:{r.Id:N}:retired"), ct);
    }
}

/// <summary>Retire with a 10-minute undo (PUB-05, BR-10, BR-13). Withdraw lives in <see cref="PublishingService"/>.</summary>
internal sealed class RetirementService(PubDbContext db, IUnitOfWork uow, IPermissionService permissions, ICurrentUser me, IAuditWriter audit,
    IOutbox outbox, IJobScheduler jobs, ITenantContext tenant, IClock clock, ICalendar calendar, IDocumentCatalogue docs, IVersionQueries versions,
    IVersionLifecycle lifecycle, PubNotifier notify) : IPublishing
{
    private Guid? Me => Guid.TryParse(me.UserId, out var id) ? id : null;

    /// <summary>People who hold the document now: the open audience of the publication in force.</summary>
    public async Task<int> AffectedAsync(Guid documentId, CancellationToken ct)
    {
        var p = await db.Publications.AsNoTracking().FirstOrDefaultAsync(x => x.DocumentId == documentId && x.Status == PublicationStatuses.Published, ct);
        return p is null ? 0 : await db.Members.CountAsync(m => m.PublicationId == p.Id && m.RemovedAt == null, ct);
    }

    public Task<RetireResult> RetireAsync(Guid documentId, string reason, DateOnly effectiveOn, CancellationToken ct) =>
        RetireAsync(documentId, reason, effectiveOn, null, ct);

    public Task<RetireResult> RetireForReviewAsync(Guid documentId, string reason, DateOnly effectiveOn, int? massConfirm, CancellationToken ct) =>
        RetireAsync(documentId, reason, effectiveOn, massConfirm, ct, trusted: true);

    public Task UndoRetireForReviewAsync(Guid retirementId, CancellationToken ct) => UndoRetireAsync(retirementId, ct, trusted: true);

    public async Task<RetireResult> RetireAsync(Guid documentId, string reason, DateOnly effectiveOn, int? massConfirm, CancellationToken ct, bool trusted = false)
    {
        if (!trusted) permissions.Require(PubPermissions.PublishRetire);
        if (string.IsNullOrWhiteSpace(reason)) throw new EpmsProblemException(422, "reason_missing");
        if (reason.Length > 1000) throw new EpmsProblemException(422, "reason_too_long");
        if (effectiveOn < calendar.Today) throw new EpmsProblemException(422, "effective_date_past");
        return await uow.ExecuteAsync(async c =>
        {
            var d = await docs.GetAsync(documentId, c) ?? throw new NotFoundException("document_not_found");
            if (d.Status != DocumentStatuses.Published) throw new EpmsProblemException(409, "not_published");
            var v = await versions.GetPublishedAsync(documentId, c) ?? throw new EpmsProblemException(409, "not_published");
            if (await db.Retirements.AnyAsync(r => r.DocumentId == documentId && r.UndoneAt == null && r.RetiredAt == null, c))
                throw new EpmsProblemException(409, "retirement_in_progress");
            var p = await db.Publications.AsNoTracking().FirstOrDefaultAsync(x => x.DocumentId == documentId && x.Status == PublicationStatuses.Published, c);
            var affected = await AffectedAsync(documentId, c);
            if (PublishGate.NeedsMassConfirm(affected) && massConfirm != affected)
                throw new EpmsProblemException(422, "mass_confirmation_required", new Dictionary<string, string[]> { ["count"] = [affected.ToString()] });
            var now = clock.UtcNow;
            var r = new Retirement
            {
                Id = Guid.CreateVersion7(), DocumentId = documentId, PublicationId = p?.Id, VersionId = v.Id, Kind = "retire", Reason = reason.Trim(),
                EffectiveOn = effectiveOn, RequestedBy = Me, RequestedAt = now, UndoUntil = UndoWindow.Until(now), Affected = affected,
            };
            db.Retirements.Add(r);
            await db.SaveChangesAsync(c);
            audit.Record("pub.retirement.requested", "lib.document", d.Code, null,
                new { retirement = r.Id, reason = r.Reason, effectiveOn, affected, undoUntil = r.UndoUntil });
            var tenantId = tenant.TenantId;
            uow.AfterCommit(() => jobs.ScheduleForTenant<RetireCommitJob>(tenantId, $"pub:retire:{r.Id:N}:commit", UndoWindow.Length,
                new RetireCommitJob.Args(r.Id)));
            return new RetireResult(r.Id, r.UndoUntil, affected);
        }, ct);
    }

    public Task UndoRetireAsync(Guid retirementId, CancellationToken ct) => UndoRetireAsync(retirementId, ct, trusted: false);

    private async Task UndoRetireAsync(Guid retirementId, CancellationToken ct, bool trusted)
    {
        if (!trusted) permissions.Require(PubPermissions.PublishRetire);
        await uow.ExecuteAsync(async c =>
        {
            var r = await db.Retirements.FromSqlRaw("SELECT * FROM pub.retirement WHERE id = {0} FOR UPDATE", retirementId).FirstOrDefaultAsync(c)
                ?? throw new NotFoundException("retirement_not_found");
            if (r.State != "pending" || !UndoWindow.IsOpen(r.UndoUntil, clock.UtcNow)) throw new EpmsProblemException(409, "undo_window_closed");
            r.UndoneAt = clock.UtcNow;
            await db.SaveChangesAsync(c);
            var d = await docs.GetAsync(r.DocumentId, c);
            outbox.Publish(new RetireUndone(r.DocumentId, r.Id));
            audit.Record("pub.retirement.undone", "lib.document", d?.Code ?? r.DocumentId.ToString(), new { state = "pending" }, new { retirement = r.Id });
        }, ct);
    }

    /// <summary>
    /// Cancels a retirement that is already committed and waiting for its effective day (state "scheduled"): the undo window is over, but
    /// the document is still in force. Needs pub.publish_retire and a reason; audited. The effective-day job then finds it cancelled and
    /// does nothing; M13 reopens a review that chose "retire" (Pub.RetireUndone).
    /// </summary>
    public async Task CancelScheduledAsync(Guid retirementId, string? reason, CancellationToken ct)
    {
        permissions.Require(PubPermissions.PublishRetire);
        if (string.IsNullOrWhiteSpace(reason)) throw new EpmsProblemException(422, "reason_missing");
        if (reason.Length > 1000) throw new EpmsProblemException(422, "reason_too_long");
        await uow.ExecuteAsync(async c =>
        {
            var r = await db.Retirements.FromSqlRaw("SELECT * FROM pub.retirement WHERE id = {0} FOR UPDATE", retirementId).FirstOrDefaultAsync(c)
                ?? throw new NotFoundException("retirement_not_found");
            if (r.State != "scheduled") throw new EpmsProblemException(409, r.State == "pending" ? "retirement_undo_instead" : "retirement_not_scheduled");
            r.UndoneAt = clock.UtcNow;
            await db.SaveChangesAsync(c);
            var d = await docs.GetAsync(r.DocumentId, c);
            outbox.Publish(new RetireUndone(r.DocumentId, r.Id));
            audit.Record("pub.retirement.cancelled", "lib.document", d?.Code ?? r.DocumentId.ToString(),
                new { state = "scheduled", retirement = r.Id, r.EffectiveOn }, new { state = "cancelled", reason = reason.Trim() });
        }, ct);
    }

    /// <summary>
    /// Ends the undo window (the job at undo_until). The version is retired now, or on its effective day when that is later
    /// (then the retirement waits as "scheduled"). Idempotent: an undone or finished retirement is left alone.
    /// </summary>
    public async Task CommitAsync(Guid retirementId, CancellationToken ct)
    {
        await uow.ExecuteAsync(async c =>
        {
            var r = await db.Retirements.FromSqlRaw("SELECT * FROM pub.retirement WHERE id = {0} FOR UPDATE", retirementId).FirstOrDefaultAsync(c);
            if (r is null || r.UndoneAt is not null || r.RetiredAt is not null) return;
            var now = clock.UtcNow;
            if (r.CommittedAt is null)
            {
                if (UndoWindow.IsOpen(r.UndoUntil, now)) return; // early run: the scheduled job comes back at undo_until
                r.CommittedAt = now;
            }
            if (r.EffectiveOn > calendar.Today)
            {
                await db.SaveChangesAsync(c);
                var local = r.EffectiveOn.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
                var at = new DateTimeOffset(local, calendar.TimeZone.GetUtcOffset(local)).ToUniversalTime();
                var tenantId = tenant.TenantId;
                uow.AfterCommit(() => jobs.ScheduleForTenant<RetireCommitJob>(tenantId, $"pub:retire:{r.Id:N}:effective", at - now, new RetireCommitJob.Args(r.Id)));
                return;
            }
            await RetireNowAsync(r, now, c);
        }, ct);
    }

    private async Task RetireNowAsync(Retirement r, DateTimeOffset now, CancellationToken ct)
    {
        var d = await docs.GetAsync(r.DocumentId, ct) ?? throw new NotFoundException("document_not_found");
        var v = await versions.GetAsync(r.VersionId, ct);
        if (v?.Status == "published") await lifecycle.MarkRetiredAsync(r.VersionId, ct);
        r.RetiredAt = now;
        if (r.PublicationId is { } pid && await db.Publications.FirstOrDefaultAsync(p => p.Id == pid, ct) is { } p)
        {
            p.Status = PublicationStatuses.Retired; p.EndedAt = now; p.Version++;
            await db.PublicationLanguages.Where(l => l.PublicationId == p.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.Status, PublicationStatuses.Retired), ct);
            // Open memberships close (kept as history): M10 cancels the open acknowledgments on Pub.DocumentRetired.
            await db.Members.Where(m => m.PublicationId == p.Id && m.RemovedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.RemovedAt, now).SetProperty(m => m.RemovedReason, "retired"), ct);
        }
        await db.SaveChangesAsync(ct);
        outbox.Publish(new DocumentRetired(r.DocumentId, r.PublicationId, r.Id, r.EffectiveOn, r.Reason));
        await notify.RetiredAsync(d, r, v?.DisplayLabel, ct);
        audit.Record("pub.document.retired", "lib.document", d.Code, new { status = DocumentStatuses.Published },
            new { retirement = r.Id, status = DocumentStatuses.Retired, reason = r.Reason, r.EffectiveOn, r.Affected });
    }
}

// ── Jobs ─────────────────────────────────────────────────────────────────────────────────────────────────────────────

/// <summary>Publishes a scheduled publication at its effective time (key pub:{id}:go). A cancelled or already published one is left alone.</summary>
internal sealed class GoLiveJob(PubDbContext db, IUnitOfWork uow, PublishingService publishing, AudienceService audience, IClock clock) : ITenantJob
{
    public sealed record Args(Guid PublicationId);

    public async Task RunAsync(TenantJobContext context, CancellationToken ct) =>
        await RunAsync(context.ArgsAs<Args>()!.PublicationId, ct);

    public async Task<bool> RunAsync(Guid publicationId, CancellationToken ct) =>
        await uow.ExecuteAsync(async c =>
        {
            var p = await db.Publications.FromSqlRaw("SELECT * FROM pub.publication WHERE id = {0} FOR UPDATE", publicationId).FirstOrDefaultAsync(c);
            if (p is null || p.Status != PublicationStatuses.Scheduled || p.EffectiveAt > clock.UtcNow) return false;
            var rule = await db.AudienceRules.AsNoTracking().FirstAsync(r => r.Id == p.AudienceRuleId, c);
            var members = AudienceEvaluator.Evaluate(AudienceJson.Read(rule.Rules), await audience.PeopleAsync(c),
                await audience.ContextAsync(AudienceJson.Read(rule.Rules), c)).Members;
            await publishing.GoLiveAsync(p, members, c);
            return true;
        }, ct);
}

/// <summary>
/// Writes a large audience (over 5,000 people) after the publish call returned: batches of 1,000, each committed on its own so a retry
/// resumes where it stopped. The publication shows its progress; the event and notifications follow once every row is in.
/// </summary>
internal sealed class MaterialiseJob(PubDbContext db, IUnitOfWork uow, PublishingService publishing, AudienceService audience, IDocumentCatalogue docs,
    IClock clock) : ITenantJob
{
    public sealed record Args(Guid PublicationId);

    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        var id = context.ArgsAs<Args>()!.PublicationId;
        var p = await db.Publications.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null || !p.Materialising) return;
        var rule = await db.AudienceRules.AsNoTracking().FirstAsync(r => r.Id == p.AudienceRuleId, ct);
        var lines = AudienceJson.Read(rule.Rules);
        var members = AudienceEvaluator.Evaluate(lines, await audience.PeopleAsync(ct), await audience.ContextAsync(lines, ct)).Members.ToList();
        var at = p.PublishedAt ?? clock.UtcNow;
        for (var i = 0; i < members.Count; i += 1000)
        {
            var batch = members.Skip(i).Take(1000).ToList();
            await uow.ExecuteAsync(async c =>
            {
                await publishing.InsertMembersAsync(id, batch, "initial", at, c);
                await db.Publications.Where(x => x.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.MaterialisedCount, Math.Min(members.Count, i + batch.Count)), c);
            }, ct);
        }
        await uow.ExecuteAsync(async c =>
        {
            var row = await db.Publications.FirstAsync(x => x.Id == id, c);
            if (!row.Materialising) return;
            row.Materialising = false; row.MaterialisedCount = members.Count; row.AudienceCountAtPublish = members.Count;
            var d = await docs.GetAsync(row.DocumentId, c) ?? throw new InvalidOperationException("document missing");
            await publishing.AnnounceAsync(row, d, members, c);
        }, ct);
    }
}

/// <summary>Commits a retirement at the end of its undo window, and again on its effective day when that is later.</summary>
internal sealed class RetireCommitJob(RetirementService retirements) : ITenantJob
{
    public sealed record Args(Guid RetirementId);

    public Task RunAsync(TenantJobContext context, CancellationToken ct) => retirements.CommitAsync(context.ArgsAs<Args>()!.RetirementId, ct);
}
