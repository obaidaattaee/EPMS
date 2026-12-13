using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Att.Domain;
using Epms.Modules.Att.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Epms.Modules.Att.Application;

/// <summary>
/// Creates, moves and cancels attestation requests (ATT-01, ATT-08, ATT-09, BR-03, BR-18). Rows are inserted in batches of 1,000 with one unnest
/// insert each (COPY is refused on row-level-secured tables); the partial unique index on open requests makes every insert idempotent.
/// </summary>
internal sealed class AssignmentService(AttDbContext db, IUnitOfWork uow, ITenantContext tenant, IClock clock, ITenantCalendar calendar, IOutbox outbox,
    IPublicationReader publications, IDocumentCatalogue docs, IReminderPolicy reminders, AttNotifier notify)
{
    public const int OnboardingDays = 14;

    public sealed record NewRequest(Guid UserId, DateTimeOffset DueAt);

    /// <summary>Pub.VersionPublished with acknowledgment required: requests for every member, per change class and frequency.</summary>
    public async Task OnPublishedAsync(Guid publicationId, string changeClass, CancellationToken ct)
    {
        var p = await publications.GetAsync(publicationId, ct);
        if (p is null || !p.Attestation.Required) return;
        var d = await docs.GetAsync(p.DocumentId, ct);
        if (d is null) return;
        var members = (await publications.MembersAsync(publicationId, ct)).ToHashSet();
        await calendar.GetAsync(ct);
        var now = clock.UtcNow;
        var due = AttDates.DueAt(now, p.Attestation.DueDays, calendar.TimeZone);
        var minor = changeClass == "minor";

        var inserted = await uow.ExecuteAsync(async c =>
        {
            var open = await db.Attestations.Where(a => a.DocumentId == p.DocumentId && AttStatuses.Open.Contains(a.Status)).ToListAsync(c);
            var stale = open.Where(a => a.VersionId != p.VersionId).ToList();
            if (minor)
            {
                // BR-03: a minor version moves open requests to the new version and keeps their dates.
                foreach (var a in stale) { a.VersionId = p.VersionId; a.VersionLabel = p.VersionLabel; a.PublicationId = p.Id; }
            }
            else if (stale.Count > 0)
            {
                foreach (var a in stale) { a.Status = AttStatuses.Cancelled; a.CancelReason = CancelReasons.SupersededByMajor; a.CancelledAt = now; }
                outbox.Publish(new AttCancelled(stale.Select(a => a.Id).ToList(), CancelReasons.SupersededByMajor));
            }
            await db.SaveChangesAsync(c);

            var hasOpen = open.Select(a => a.UserId).ToHashSet();
            var completedAny = (await db.Attestations.AsNoTracking().Where(a => a.DocumentId == p.DocumentId && a.Status == AttStatuses.Completed)
                .Select(a => new { a.UserId, a.VersionId }).ToListAsync(c));
            var skip = minor || p.Attestation.Frequency == AttestationFrequencies.Once
                ? completedAny.Select(x => x.UserId).ToHashSet()           // minor or once: completed people are not asked again
                : completedAny.Where(x => x.VersionId == p.VersionId).Select(x => x.UserId).ToHashSet();
            var targets = members.Where(u => !skip.Contains(u) && (!hasOpen.Contains(u) || stale.Any(s => s.UserId == u && !minor))).ToList();
            return await InsertAsync(targets.Select(u => new NewRequest(u, due)).ToList(), d, p.VersionId, p.VersionLabel, p.Id, p.Attestation.CampaignId,
                AttSources.Publication, now, c);
        }, ct);
        await AnnounceAsync(inserted, d, p.Id, AttSources.Publication, due, $"att:pub:{p.Id:N}", ct);
    }

    /// <summary>Pub.AudienceMembershipChanged: joiners get an onboarding due date (ATT-08); people who leave the audience are cancelled.</summary>
    public async Task OnMembershipChangedAsync(Guid publicationId, IReadOnlyList<Guid> added, IReadOnlyList<Guid> removed, string reason, CancellationToken ct)
    {
        var p = await publications.GetAsync(publicationId, ct);
        if (p is null || p.Status != PublicationStatuses.Published) return;
        var now = clock.UtcNow;
        if (removed.Count > 0)
            await CancelAsync(a => a.PublicationId == p.Id && removed.Contains(a.UserId),
                reason == "leaver" ? CancelReasons.UserLeft : CancelReasons.LeftAudience, ct);
        if (added.Count == 0 || !p.Attestation.Required || !await publications.AcceptsNewAssignmentsAsync(p.DocumentId, ct)) return;
        var d = await docs.GetAsync(p.DocumentId, ct);
        if (d is null) return;
        await calendar.GetAsync(ct);
        var joiner = reason == "joiner";
        var days = joiner ? await OnboardingDaysAsync(ct) : p.Attestation.DueDays;
        var due = AttDates.DueAt(now, days, calendar.TimeZone);
        var inserted = await uow.ExecuteAsync(async c =>
        {
            var done = (await db.Attestations.AsNoTracking().Where(a => a.VersionId == p.VersionId && added.Contains(a.UserId)
                && (a.Status == AttStatuses.Completed || AttStatuses.Open.Contains(a.Status))).Select(a => a.UserId).ToListAsync(c)).ToHashSet();
            var targets = added.Where(u => !done.Contains(u)).Select(u => new NewRequest(u, due)).ToList();
            return await InsertAsync(targets, d, p.VersionId, p.VersionLabel, p.Id, null, joiner ? AttSources.Joiner : AttSources.Publication, now, c);
        }, ct);
        await AnnounceAsync(inserted, d, p.Id, joiner ? AttSources.Joiner : AttSources.Publication, due, $"att:pub:{p.Id:N}:{reason}:{now:yyyyMMddHHmmss}", ct);
    }

    public async Task<int> OnboardingDaysAsync(CancellationToken ct)
    {
        try { return (await reminders.GetAsync(ReminderKinds.Attestation, ct)).DefaultDueDays ?? OnboardingDays; }
        catch (InvalidOperationException) { return OnboardingDays; }
    }

    /// <summary>BR-18 and BR-10: open requests are cancelled with a reason and kept (history, exports).</summary>
    public async Task<int> CancelAsync(System.Linq.Expressions.Expression<Func<Attestation, bool>> filter, string reason, CancellationToken ct)
    {
        var now = clock.UtcNow;
        return await uow.ExecuteAsync(async c =>
        {
            var rows = await db.Attestations.Where(a => AttStatuses.Open.Contains(a.Status)).Where(filter).ToListAsync(c);
            if (rows.Count == 0) return 0;
            foreach (var a in rows) { a.Status = AttStatuses.Cancelled; a.CancelReason = reason; a.CancelledAt = now; }
            await db.SaveChangesAsync(c);
            outbox.Publish(new AttCancelled(rows.Select(a => a.Id).ToList(), reason));
            return rows.Count;
        }, ct);
    }

    /// <summary>Inserts the requests that are not already open (idempotent) and returns the people who got a new one.</summary>
    public async Task<IReadOnlyList<Guid>> InsertAsync(IReadOnlyList<NewRequest> requests, DocumentInfo d, Guid versionId, string versionLabel,
        Guid? publicationId, Guid? campaignId, string source, DateTimeOffset at, CancellationToken ct)
    {
        var result = new List<Guid>();
        var tenantId = tenant.TenantId;
        foreach (var batch in requests.Chunk(1000))
        {
            var ids = batch.Select(_ => Guid.CreateVersion7()).ToArray();
            var users = batch.Select(r => r.UserId).ToArray();
            var dues = batch.Select(r => r.DueAt.UtcDateTime).ToArray();
            var conn = (NpgsqlConnection)db.Database.GetDbConnection();
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = (NpgsqlTransaction?)db.Database.CurrentTransaction?.GetDbTransaction();
            cmd.CommandText =
                """
                INSERT INTO att.attestation (id, tenant_id, user_id, document_id, version_id, version_label, publication_id, campaign_id, status, assigned_at, due_at, source)
                SELECT x.id, @t, x.u, @d, @v, @label, @p, @c, 'assigned', @at, x.due, @source FROM unnest(@ids, @users, @dues) AS x(id, u, due)
                ON CONFLICT (user_id, version_id) WHERE status IN ('assigned', 'in_progress', 'overdue') DO NOTHING
                RETURNING user_id
                """;
            cmd.Parameters.Add(new NpgsqlParameter("t", tenantId));
            cmd.Parameters.Add(new NpgsqlParameter("d", d.Id));
            cmd.Parameters.Add(new NpgsqlParameter("v", versionId));
            cmd.Parameters.Add(new NpgsqlParameter("label", versionLabel));
            cmd.Parameters.Add(new NpgsqlParameter("p", NpgsqlDbType.Uuid) { Value = (object?)publicationId ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Uuid) { Value = (object?)campaignId ?? DBNull.Value });
            cmd.Parameters.Add(new NpgsqlParameter("at", at.UtcDateTime));
            cmd.Parameters.Add(new NpgsqlParameter("source", source));
            cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = ids });
            cmd.Parameters.Add(new NpgsqlParameter("users", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = users });
            cmd.Parameters.Add(new NpgsqlParameter("dues", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz) { Value = dues });
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct)) result.Add(reader.GetGuid(0));
        }
        if (result.Count > 0) outbox.Publish(new AttAssigned(d.Id, versionId, publicationId, campaignId, source, result.Count));
        return result;
    }

    /// <summary>attestation.assigned once per new request (the dedup key carries the publication or campaign).</summary>
    public async Task AnnounceAsync(IReadOnlyList<Guid> users, DocumentInfo d, Guid? publicationId, string source, DateTimeOffset due, string dedup, CancellationToken ct)
    {
        if (users.Count == 0) return;
        var en = await notify.DateAsync(due, "en", ct);
        var ar = await notify.DateAsync(due, "ar", ct);
        await uow.ExecuteAsync(c => notify.RaiseAsync("attestation.assigned", users, d.Code, dedup,
            lang => new Dictionary<string, string> { ["due_date"] = lang == "ar" ? ar : en }, c), ct);
    }
}

// ── Event handlers (outbox jobs) ─────────────────────────────────────────────────────────────────────────────────

internal sealed class PublishedHandler(AssignmentService s) : IIntegrationEventHandler<VersionPublished>
{
    public Task HandleAsync(VersionPublished evt, CancellationToken ct) =>
        evt.AttestationRequired ? s.OnPublishedAsync(evt.PublicationId, evt.ChangeClass, ct) : Task.CompletedTask;
}

internal sealed class MembershipHandler(AssignmentService s) : IIntegrationEventHandler<AudienceMembershipChanged>
{
    public Task HandleAsync(AudienceMembershipChanged evt, CancellationToken ct) => s.OnMembershipChangedAsync(evt.PublicationId, evt.Added, evt.Removed, evt.Reason, ct);
}

internal sealed class RetiredHandler(AssignmentService s) : IIntegrationEventHandler<DocumentRetired>
{
    public Task HandleAsync(DocumentRetired evt, CancellationToken ct) => s.CancelAsync(a => a.DocumentId == evt.DocumentId, CancelReasons.DocumentRetired, ct);
}

internal sealed class UserLeftHandler(AssignmentService s) : IIntegrationEventHandler<UserDeactivated>
{
    public Task HandleAsync(UserDeactivated evt, CancellationToken ct) => s.CancelAsync(a => a.UserId == evt.UserId, CancelReasons.UserLeft, ct);
}

/// <summary>A new joiner matching an active rolling campaign gets its documents with the campaign's onboarding days (ATT-07, ATT-08).</summary>
internal sealed class RollingCampaignJoinerHandler(CampaignService campaigns) : IIntegrationEventHandler<UserProvisioned>
{
    public Task HandleAsync(UserProvisioned evt, CancellationToken ct) => campaigns.OnJoinerAsync(evt.UserId, ct);
}
