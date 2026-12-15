using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Time;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Cmp.Contracts;
using Epms.Modules.Exc.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Loc.Contracts;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Rev.Contracts;
using Epms.Modules.Rpt.Domain;
using Epms.Modules.Rpt.Infrastructure;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Workflow.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Rpt.Application;

/// <summary>
/// Builds the rpt read model from other modules' query contracts (never their tables, SDC-02). Every refresh is an idempotent upsert of the
/// current state by natural key, so replaying an event, or running the catch-up, never double counts (SDC-07).
/// </summary>
internal sealed class Projector(RptDbContext db, IDocumentCatalogue docs, IVersionQueries versions, IReviewQuery reviews, IAttestationReader att,
    IApprovalReader wf, IUserDirectory users, IClock clock)
{
    /// <summary>Refreshes the given documents, or every document when null. Documents that no longer exist are removed.</summary>
    public async Task RefreshDocumentsAsync(IReadOnlyCollection<Guid>? ids, CancellationToken ct)
    {
        var list = ids ?? await docs.ListIdsAsync(ct);
        foreach (var chunk in list.Distinct().Chunk(500))
        {
            var infos = (await docs.GetManyAsync(chunk, ct)).ToDictionary(d => d.Id);
            var schedules = await reviews.GetSchedulesAsync(chunk, ct);
            var existing = await db.Documents.Where(d => chunk.Contains(d.DocumentId)).ToDictionaryAsync(d => d.DocumentId, ct);
            foreach (var id in chunk)
            {
                if (!infos.TryGetValue(id, out var d))
                {
                    if (existing.TryGetValue(id, out var gone)) db.Documents.Remove(gone);
                    continue;
                }
                var row = existing.GetValueOrDefault(id);
                if (row is null) { row = new FactDocument { DocumentId = id }; db.Documents.Add(row); }
                var vs = await versions.ListAsync(id, ct);
                var sched = schedules.GetValueOrDefault(id);
                (row.Code, row.TypeCode, row.TitleEn, row.TitleAr, row.Classification, row.Status, row.OwnerId, row.DepartmentCode) =
                    (d.Code, d.TypeCode, d.TitleEn, d.TitleAr, d.Classification, d.Status, d.OwnerId, d.DepartmentCode);
                (row.MasterLanguage, row.Languages, row.TranslationStatus, row.AttestationRequired) =
                    (d.MasterLanguage, [.. d.Languages], d.TranslationStatus, d.AttestationRequired);
                row.PublishedAt = vs.Where(v => v.PublishedAt is not null).Select(v => v.PublishedAt).Max();
                row.RetiredAt = d.Status is DocumentStatuses.Retired or DocumentStatuses.Archived ? vs.Select(v => v.RetiredAt).Max() ?? row.RetiredAt ?? clock.UtcNow : null;
                row.NextReviewDate = sched?.NextReviewDate ?? d.NextReviewDate;
                row.IsReviewOverdue = sched?.IsOverdue ?? false;
                row.DaysOverdue = sched?.DaysOverdue ?? 0;
                row.UpdatedAt = clock.UtcNow;
            }
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task RemoveDocumentAsync(Guid id, CancellationToken ct)
    {
        if (await db.Documents.FirstOrDefaultAsync(d => d.DocumentId == id, ct) is { } row) db.Documents.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Refreshes one document's attestations, the given ones, or all of them (catch-up) when both are null.</summary>
    public async Task RefreshAttestationsAsync(Guid? documentId, IReadOnlyCollection<Guid>? attestationIds, CancellationToken ct)
    {
        var rows = await att.ListForReportingAsync(documentId, attestationIds, ct);
        var people = new Dictionary<Guid, UserSummary>();
        foreach (var chunk in rows.Select(r => r.UserId).Distinct().Chunk(2000))
            foreach (var u in await users.GetManyAsync(chunk, ct)) people[u.Id] = u;
        foreach (var chunk in rows.Chunk(2000))
        {
            var ids = chunk.Select(r => r.AttestationId).ToArray();
            var existing = await db.Attestations.Where(a => ids.Contains(a.AttestationId)).ToDictionaryAsync(a => a.AttestationId, ct);
            foreach (var r in chunk)
            {
                var row = existing.GetValueOrDefault(r.AttestationId);
                if (row is null) { row = new FactAttestation { AttestationId = r.AttestationId }; db.Attestations.Add(row); }
                var p = people.GetValueOrDefault(r.UserId);
                (row.UserId, row.DocumentId, row.VersionId, row.Status, row.AssignedAt, row.DueAt, row.CompletedAt) =
                    (r.UserId, r.DocumentId, r.VersionId, r.Status, r.AssignedAt, r.DueAt, r.CompletedAt);
                (row.DepartmentCode, row.ManagerId, row.UpdatedAt) = (p?.OrgUnitCode ?? "", p?.ManagerId, clock.UtcNow);
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>Refreshes one approval instance and its decided tasks, or every instance (catch-up) when null.</summary>
    public async Task RefreshWorkflowAsync(Guid? instanceId, CancellationToken ct)
    {
        var instances = await wf.InstanceFactsAsync(instanceId, ct);
        var tasks = await wf.DecidedTaskFactsAsync(instanceId, ct);
        var subjects = new Dictionary<Guid, Guid?>();
        async Task<Guid?> DocumentOf(string kind, Guid subject)
        {
            if (kind != SubjectKinds.DocumentVersion) return null;
            if (!subjects.TryGetValue(subject, out var d)) subjects[subject] = d = (await versions.GetAsync(subject, ct))?.DocumentId;
            return d;
        }
        var owners = await db.Documents.AsNoTracking().ToDictionaryAsync(d => d.DocumentId, d => d.OwnerId, ct);

        var ids = instances.Select(i => i.InstanceId).ToArray();
        var have = await db.Instances.Where(i => ids.Contains(i.InstanceId)).ToDictionaryAsync(i => i.InstanceId, ct);
        foreach (var i in instances)
        {
            var row = have.GetValueOrDefault(i.InstanceId);
            if (row is null) { row = new FactWorkflowInstance { InstanceId = i.InstanceId }; db.Instances.Add(row); }
            var doc = await DocumentOf(i.SubjectKind, i.SubjectId);
            (row.SubjectKind, row.SubjectId, row.DocumentId, row.OwnerId, row.Status, row.FastTrack, row.StartedAt, row.EndedAt) =
                (i.SubjectKind, i.SubjectId, doc, doc is { } x ? owners.GetValueOrDefault(x) : null, i.Status, i.FastTrack, i.StartedAt, i.EndedAt);
        }
        var taskIds = tasks.Select(t => t.TaskId).ToArray();
        var haveTasks = await db.Steps.Where(s => taskIds.Contains(s.TaskId)).ToDictionaryAsync(s => s.TaskId, ct);
        foreach (var t in tasks)
        {
            var row = haveTasks.GetValueOrDefault(t.TaskId);
            if (row is null) { row = new FactWorkflowStep { TaskId = t.TaskId }; db.Steps.Add(row); }
            var doc = await DocumentOf(t.SubjectKind, t.SubjectId);
            (row.InstanceId, row.SubjectKind, row.DocumentId, row.OwnerId, row.StepNameEn, row.StepNameAr, row.AssigneeId) =
                (t.InstanceId, t.SubjectKind, doc, doc is { } x ? owners.GetValueOrDefault(x) : null, t.StepNameEn, t.StepNameAr, t.AssigneeId);
            (row.CreatedAt, row.DecidedAt, row.DueAt, row.Decision, row.SodDisabled, row.FastTrack) =
                (t.CreatedAt, t.DecidedAt, t.DueAt, t.Decision, t.SodDisabled, t.FastTrack);
            // Never negative: seeded or imported tasks can carry a decision time before the task row was written (FS-M17-4).
            row.Hours = Math.Max(0, Math.Round((decimal)(t.DecidedAt - t.CreatedAt).TotalHours, 2));
            row.WithinSla = t.DueAt is not { } due || t.DecidedAt <= due;
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>rpt.projection-catchup: rebuilds every projection for the tenant from the source modules (admin / DR use, and the seed).</summary>
    public async Task CatchUpAsync(CancellationToken ct)
    {
        await RefreshDocumentsAsync(null, ct);
        var known = (await docs.ListIdsAsync(ct)).ToHashSet();
        await db.Documents.Where(d => !known.Contains(d.DocumentId)).ExecuteDeleteAsync(ct);
        await RefreshAttestationsAsync(null, null, ct);
        await RefreshWorkflowAsync(null, ct);
    }
}

/// <summary>Stable feed ids shared by the live handlers and the seed backfill.</summary>
internal static class FeedIds
{
    public static Guid Of(string text) => new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
    public static Guid Step(Guid taskId) => Of($"feed:step:{taskId}");
    public static Guid Attestation(Guid attestationId) => Of($"feed:att:{attestationId}");
}

/// <summary>Writes one live-activity row per source event (keyed by the event id: a redelivery adds nothing).</summary>
internal sealed class FeedWriter(RptDbContext db)
{
    public async Task AddAsync(IntegrationEvent evt, Guid? actor, string verb, string icon, string tone, Guid? documentId, string objectType, string objectId,
        string? labelEn, string? labelAr, CancellationToken ct, Guid? id = null)
    {
        // Items about one source row (a decision, an acknowledgment) are keyed by that row, so the seed backfill and the live event can't both
        // add it (FS-M17-6); other items by the event id.
        var key = id ?? evt.EventId;
        if (await db.Feed.AnyAsync(f => f.Id == key, ct)) return;
        var doc = documentId is { } d ? await db.Documents.AsNoTracking().FirstOrDefaultAsync(x => x.DocumentId == d, ct) : null;
        db.Feed.Add(new ActivityItem
        {
            Id = key, At = evt.OccurredAt, ActorId = actor, VerbKey = verb, Icon = icon, Tone = tone, ObjectType = objectType, ObjectId = objectId,
            ObjectLabelEn = labelEn ?? doc?.TitleEn ?? doc?.Code, ObjectLabelAr = labelAr ?? doc?.TitleAr ?? doc?.TitleEn ?? doc?.Code,
            ScopeDepartmentCode = doc?.DepartmentCode, ScopeOwnerId = doc?.OwnerId, // Unknown document: treat as restricted so the item is checked (and hidden unless visible).
            Classification = doc?.Classification ?? (documentId is null ? "internal" : "restricted"), DocumentId = documentId,
        });
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Event handlers feeding the read model (docs/14 events). Each one refreshes the affected rows from the owning module's query contract, so the
/// handler is idempotent on its own; the kernel inbox adds de-duplication on top (SDC-07).
/// </summary>
internal sealed class RptProjectionHandler(Projector p, FeedWriter feed, RptDbContext db, ICalendar calendar, IUnitOfWork uow) :
    IIntegrationEventHandler<DocumentCreated>, IIntegrationEventHandler<DocumentMetadataChanged>, IIntegrationEventHandler<DocumentStatusChanged>,
    IIntegrationEventHandler<DocumentOwnerChanged>, IIntegrationEventHandler<DocumentDeleted>, IIntegrationEventHandler<VersionPublished>,
    IIntegrationEventHandler<DocumentRetired>, IIntegrationEventHandler<DocumentWithdrawn>, IIntegrationEventHandler<TranslationStatusChanged>,
    IIntegrationEventHandler<ReviewDue>, IIntegrationEventHandler<ReviewCompleted>, IIntegrationEventHandler<OwnershipTransferred>,
    IIntegrationEventHandler<AttAssigned>, IIntegrationEventHandler<AttCompleted>, IIntegrationEventHandler<AttDeclined>,
    IIntegrationEventHandler<AttOverdue>, IIntegrationEventHandler<AttCancelled>, IIntegrationEventHandler<InstanceStarted>,
    IIntegrationEventHandler<TaskDecided>, IIntegrationEventHandler<InstanceApproved>, IIntegrationEventHandler<InstanceRejected>,
    IIntegrationEventHandler<InstanceReturned>, IIntegrationEventHandler<InstanceCancelled>, IIntegrationEventHandler<SessionStarted>,
    IIntegrationEventHandler<MappingAdded>, IIntegrationEventHandler<ExceptionSubmitted>, IIntegrationEventHandler<ExceptionApproved>
{
    public static readonly Type[] Events =
    [
        typeof(DocumentCreated), typeof(DocumentMetadataChanged), typeof(DocumentStatusChanged), typeof(DocumentOwnerChanged), typeof(DocumentDeleted),
        typeof(VersionPublished), typeof(DocumentRetired), typeof(DocumentWithdrawn), typeof(TranslationStatusChanged), typeof(ReviewDue),
        typeof(ReviewCompleted), typeof(OwnershipTransferred), typeof(AttAssigned), typeof(AttCompleted), typeof(AttDeclined), typeof(AttOverdue),
        typeof(AttCancelled), typeof(InstanceStarted), typeof(TaskDecided), typeof(InstanceApproved), typeof(InstanceRejected), typeof(InstanceReturned),
        typeof(InstanceCancelled), typeof(SessionStarted), typeof(MappingAdded), typeof(ExceptionSubmitted), typeof(ExceptionApproved),
    ];

    private Task Run(Func<CancellationToken, Task> work, CancellationToken ct) => uow.ExecuteAsync(work, ct);
    private Task Doc(Guid id, CancellationToken ct) => p.RefreshDocumentsAsync([id], ct);

    public Task HandleAsync(DocumentCreated e, CancellationToken ct) => Run(async c =>
    {
        await Doc(e.DocumentId, c);
        await feed.AddAsync(e, e.OwnerId, "created", "file-plus-2", "t-navy", e.DocumentId, "document", e.Code, null, null, c);
    }, ct);
    public Task HandleAsync(DocumentMetadataChanged e, CancellationToken ct) => Run(c => Doc(e.DocumentId, c), ct);
    public Task HandleAsync(DocumentStatusChanged e, CancellationToken ct) => Run(c => Doc(e.DocumentId, c), ct);
    public Task HandleAsync(DocumentOwnerChanged e, CancellationToken ct) => Run(c => Doc(e.DocumentId, c), ct);
    public Task HandleAsync(DocumentDeleted e, CancellationToken ct) => Run(c => p.RemoveDocumentAsync(e.DocumentId, c), ct);
    public Task HandleAsync(VersionPublished e, CancellationToken ct) => Run(async c =>
    {
        await Doc(e.DocumentId, c);
        if (!e.Silent) await feed.AddAsync(e, e.ActorId, "published", "send", "t-green", e.DocumentId, "document", e.DocumentId.ToString(), null, null, c);
    }, ct);
    public Task HandleAsync(DocumentRetired e, CancellationToken ct) => Run(async c =>
    {
        await Doc(e.DocumentId, c);
        await feed.AddAsync(e, null, "retired", "archive", "t-slate", e.DocumentId, "document", e.DocumentId.ToString(), null, null, c);
    }, ct);
    public Task HandleAsync(DocumentWithdrawn e, CancellationToken ct) => Run(c => Doc(e.DocumentId, c), ct);
    public Task HandleAsync(TranslationStatusChanged e, CancellationToken ct) => Run(c => Doc(e.DocumentId, c), ct);
    public Task HandleAsync(ReviewDue e, CancellationToken ct) => Run(c => Doc(e.DocumentId, c), ct);
    public Task HandleAsync(OwnershipTransferred e, CancellationToken ct) => Run(c => p.RefreshDocumentsAsync(e.DocumentIds, c), ct);

    public Task HandleAsync(ReviewCompleted e, CancellationToken ct) => Run(async c =>
    {
        var before = await db.Documents.AsNoTracking().FirstOrDefaultAsync(d => d.DocumentId == e.DocumentId, c);
        if (!await db.ReviewCycles.AnyAsync(r => r.CycleId == e.CycleId, c))
        {
            var due = before?.NextReviewDate;
            var done = DateOnly.FromDateTime(calendar.ToTenantTime(e.OccurredAt).DateTime);
            db.ReviewCycles.Add(new FactReviewCycle
            {
                CycleId = e.CycleId, DocumentId = e.DocumentId, OwnerId = before?.OwnerId, DueDate = due, CompletedAt = e.OccurredAt, Outcome = e.Outcome,
                DaysLate = due is { } d && done > d ? done.DayNumber - d.DayNumber : 0,
            });
            await db.SaveChangesAsync(c);
        }
        await Doc(e.DocumentId, c);
        await feed.AddAsync(e, e.ActorId, "reviewed", "calendar-check", "t-teal", e.DocumentId, "document", e.DocumentId.ToString(), null, null, c);
    }, ct);

    public Task HandleAsync(AttAssigned e, CancellationToken ct) => Run(c => p.RefreshAttestationsAsync(e.DocumentId, null, c), ct);
    public Task HandleAsync(AttCompleted e, CancellationToken ct) => Run(async c =>
    {
        await p.RefreshAttestationsAsync(null, [e.AttestationId], c);
        await feed.AddAsync(e, e.UserId, "acknowledged", "check-circle-2", "t-green", e.DocumentId, "document", e.DocumentId.ToString(), null, null, c,
            FeedIds.Attestation(e.AttestationId));
    }, ct);
    public Task HandleAsync(AttDeclined e, CancellationToken ct) => Run(c => p.RefreshAttestationsAsync(null, [e.AttestationId], c), ct);
    public Task HandleAsync(AttOverdue e, CancellationToken ct) => Run(c => p.RefreshAttestationsAsync(null, e.AttestationIds, c), ct);
    public Task HandleAsync(AttCancelled e, CancellationToken ct) => Run(c => p.RefreshAttestationsAsync(null, e.AttestationIds, c), ct);

    public Task HandleAsync(InstanceStarted e, CancellationToken ct) => Run(c => p.RefreshWorkflowAsync(e.InstanceId, c), ct);
    public Task HandleAsync(TaskDecided e, CancellationToken ct) => Run(async c =>
    {
        await p.RefreshWorkflowAsync(e.InstanceId, c);
        var inst = await db.Instances.AsNoTracking().FirstOrDefaultAsync(i => i.InstanceId == e.InstanceId, c);
        if (inst?.DocumentId is { } doc && e.Decision is Decisions.Approve or Decisions.Reject or Decisions.Return)
            await feed.AddAsync(e, e.DecidedBy, "decided." + e.Decision, "stamp", e.Decision == Decisions.Approve ? "t-green" : "t-amber", doc, "document",
                doc.ToString(), null, null, c, FeedIds.Step(e.TaskId));
    }, ct);
    public Task HandleAsync(InstanceApproved e, CancellationToken ct) => Run(c => p.RefreshWorkflowAsync(e.InstanceId, c), ct);
    public Task HandleAsync(InstanceRejected e, CancellationToken ct) => Run(c => p.RefreshWorkflowAsync(e.InstanceId, c), ct);
    public Task HandleAsync(InstanceReturned e, CancellationToken ct) => Run(c => p.RefreshWorkflowAsync(e.InstanceId, c), ct);
    public Task HandleAsync(InstanceCancelled e, CancellationToken ct) => Run(c => p.RefreshWorkflowAsync(e.InstanceId, c), ct);

    public Task HandleAsync(SessionStarted e, CancellationToken ct) => Run(async c =>
    {
        if (await db.Sessions.AnyAsync(s => s.SessionId == e.SessionId, c)) return;
        var mobile = e.AuthMethod.Contains("mobile", StringComparison.OrdinalIgnoreCase);
        db.Sessions.Add(new FactSession { SessionId = e.SessionId, UserId = e.UserId, At = e.OccurredAt, Mobile = mobile });
        var local = calendar.ToTenantTime(e.OccurredAt);
        var day = DateOnly.FromDateTime(local.DateTime);
        var hour = (short)local.Hour;
        var cell = await db.ActivityHours.FirstOrDefaultAsync(h => h.Day == day && h.Hour == hour, c);
        if (cell is null) { cell = new ActivityHour { Day = day, Hour = hour }; db.ActivityHours.Add(cell); }
        cell.Sessions++;
        if (mobile) cell.MobileSessions++;
        await db.SaveChangesAsync(c);
    }, ct);

    public Task HandleAsync(MappingAdded e, CancellationToken ct) => Run(c =>
        feed.AddAsync(e, null, "mapped", "map", "t-teal", e.DocumentId, "control", e.ControlCode, e.ControlCode, e.ControlCode, c), ct);
    public Task HandleAsync(ExceptionSubmitted e, CancellationToken ct) => Run(c =>
        feed.AddAsync(e, e.RequesterId, "exception_requested", "file-warning", "t-amber", e.DocumentId, "exception", e.Code, e.Code, e.Code, c), ct);
    public Task HandleAsync(ExceptionApproved e, CancellationToken ct) => Run(c =>
        feed.AddAsync(e, null, "exception_approved", "file-check-2", "t-green", e.DocumentId, "exception", e.Code, e.Code, e.Code, c), ct);
}

/// <summary>Job "rpt.projection-catchup" (admin / DR and the seed).</summary>
internal sealed class CatchUpJob(Projector p, IUnitOfWork uow) : ITenantJob
{
    public Task RunAsync(TenantJobContext context, CancellationToken ct) => uow.ExecuteAsync(c => p.CatchUpAsync(c), ct);
}
