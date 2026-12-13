using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Rev.Contracts;
using Epms.Modules.Rev.Domain;
using Epms.Modules.Rev.Infrastructure;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Rev.Application;

public sealed record RetentionPreview(Guid VersionId, Guid DocumentId, string DocumentCode, string? VersionLabel, string TypeCode, string Action,
    IReadOnlyList<Guid> HoldIds, DateOnly? EndedOn);
public sealed record RetentionRunResult(Guid RunId, bool DryRun, DateOnly Today, int Archived, int Purged, int Skipped, IReadOnlyList<RetentionPreview> Actions);
public sealed record RetentionActionDto(Guid Id, Guid RunId, Guid VersionId, Guid DocumentId, string DocumentCode, string? VersionLabel, string Action,
    IReadOnlyList<Guid> HoldIds, DateTimeOffset At);

public sealed record HoldDto(Guid Id, string NameEn, string? NameAr, string? MatterRef, string ScopeType, string? ScopeRef, string? ScopeNameEn,
    string? ScopeNameAr, string Reason, ReviewPerson? PlacedBy, DateTimeOffset PlacedAt, ReviewPerson? ReleasedBy, DateTimeOffset? ReleasedAt,
    string? ReleaseReason, int ItemsHeld, bool Active);
public sealed record HoldKpis(int Active, int ItemsPreserved, int PurgesSkipped, int ReleasedThisYear);
public sealed record HoldListResult(IReadOnlyList<HoldDto> Items, HoldKpis Kpis, bool CanManage);
public sealed record PlaceHoldRequest(string? NameEn, string? NameAr, string? MatterRef, string? ScopeType, string? ScopeRef, string? Reason);
public sealed record ReleaseHoldRequest(string? Reason);

/// <summary>REV-05, NFR-RET-01, BR-13, BR-16: archive and purge old versions by type, never under a legal hold.</summary>
internal sealed class RetentionService(RevDbContext db, IUnitOfWork uow, RevAccess access, IDocumentCatalogue docs, IDocumentTypeCatalogue types,
    IVersionQueries versions, IVersionLifecycle lifecycle, IContentPurger content, IFileService files, IOrgDirectory org, IUserDirectory users,
    ITenantCalendar calendar, IClock clock, IAuditWriter audit, IOutbox outbox, TypeRules rules) : IRetentionQuery
{
    private const int MinReasonLength = 10;

    private sealed record Candidate(RetentionCandidate V, DocumentVersionInfo Info);

    /// <summary>Versions retention acts on (superseded, retired, archived).</summary>
    private static readonly string[] RetentionStatuses = ["superseded", "retired", "archived"];
    /// <summary>Every version a hold preserves: anything not yet purged, in force or not.</summary>
    private static readonly string[] AllStatuses = ["draft", "in_review", "approved", "published", "superseded", "retired", "archived"];

    private async Task<List<Candidate>> CandidatesAsync(CancellationToken ct, bool all = false)
    {
        var list = new List<DocumentVersionInfo>();
        foreach (var status in all ? AllStatuses : RetentionStatuses) list.AddRange(await versions.ListByStatusAsync(status, ct));
        var documents = (await docs.GetManyAsync([.. list.Select(v => v.DocumentId).Distinct()], ct)).ToDictionary(d => d.Id);
        DateOnly? Day(DateTimeOffset? at) => at is { } x ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(x, calendar.TimeZone).DateTime) : null;
        return list.Where(v => documents.ContainsKey(v.DocumentId)).Select(v =>
        {
            var d = documents[v.DocumentId];
            return new Candidate(new RetentionCandidate(v.Id, d.Id, d.Code, d.TypeCode, d.DepartmentCode, v.Status, Day(v.SupersededAt ?? v.RetiredAt),
                Day(v.ArchivedAt), v.PurgedAt is not null, v.Status == "published"), v);
        }).ToList();
    }

    private async Task<List<HoldScope>> ActiveHoldsAsync(CancellationToken ct) =>
        (await db.Holds.AsNoTracking().Where(h => h.ReleasedAt == null).ToListAsync(ct)).Select(h => new HoldScope(h.Id, h.ScopeType, h.ScopeRef)).ToList();

    public async Task<RetentionRunResult> RunAsync(bool dryRun, CancellationToken ct)
    {
        await calendar.GetAsync(ct);
        var today = calendar.Today;
        var runId = Guid.CreateVersion7();
        var holds = await ActiveHoldsAsync(ct);
        var periods = new Dictionary<string, (int Archive, int Purge, Guid? Snapshot)>();
        var plan = new List<RetentionPreview>();
        foreach (var c in (await CandidatesAsync(ct)).OrderBy(c => c.V.DocumentCode, StringComparer.Ordinal))
        {
            if (!periods.TryGetValue(c.V.TypeCode, out var p))
            {
                var (archive, purge, _) = await rules.GetAsync(c.V.TypeCode, ct);
                periods[c.V.TypeCode] = p = (archive, purge, dryRun ? null : await SnapshotAsync(c.V.TypeCode, archive, purge, ct));
            }
            // A type without retention years keeps its archived versions (purge period 0 = never).
            var action = RetentionRules.Due(c.V, p.Archive, p.Purge > 0 ? p.Purge : int.MaxValue / 2, today);
            if (action is null) continue;
            var matching = action == RetentionActions.Purge ? RetentionRules.MatchingHolds(c.V, holds) : [];
            if (matching.Count > 0) action = RetentionActions.SkippedHold;
            plan.Add(new RetentionPreview(c.V.VersionId, c.V.DocumentId, c.V.DocumentCode, c.Info.Label, c.V.TypeCode, action, matching, c.V.EndedOn));
            if (dryRun) continue;
            await ApplyAsync(runId, c, action, matching, p.Snapshot, ct);
        }
        return new RetentionRunResult(runId, dryRun, today, plan.Count(a => a.Action == RetentionActions.Archive), plan.Count(a => a.Action == RetentionActions.Purge),
            plan.Count(a => a.Action == RetentionActions.SkippedHold), plan);
    }

    private async Task ApplyAsync(Guid runId, Candidate c, string action, IReadOnlyList<Guid> holds, Guid? snapshot, CancellationToken ct)
    {
        var orphanFiles = new List<Guid>();
        await uow.ExecuteAsync(async t =>
        {
            if (action == RetentionActions.Archive)
            {
                await lifecycle.ArchiveAsync(c.V.VersionId, t);
                await uow.FlushAsync(t);
                outbox.Publish(new VersionArchived(c.V.DocumentId, c.V.VersionId));
                audit.Record("retention.archived", "lib.document", c.V.DocumentCode, after: new { version = c.V.VersionId, label = c.Info.Label, run = runId });
            }
            else if (action == RetentionActions.Purge)
            {
                // BR-13: only the archived version's content and files go; its row stays as the tombstone (id, label, hashes, dates).
                await lifecycle.MarkPurgedAsync(c.V.VersionId, t);
                await uow.FlushAsync(t); // the content triggers read purged_at
                foreach (var f in await content.PurgeContentAsync(c.V.VersionId, t))
                    if (!await content.FileInUseAsync(f, t)) orphanFiles.Add(f);
                outbox.Publish(new VersionPurged(c.V.DocumentId, c.V.VersionId));
                audit.Record("retention.purged", "lib.document", c.V.DocumentCode,
                    after: new { version = c.V.VersionId, label = c.Info.Label, hash = c.Info.ContentHash, run = runId, files = orphanFiles.Count });
            }
            else audit.Record("retention.skipped_hold", "lib.document", c.V.DocumentCode, after: new { version = c.V.VersionId, holds, run = runId });
            db.Actions.Add(new RetentionAction { Id = Guid.CreateVersion7(), JobRunId = runId, VersionId = c.V.VersionId, DocumentId = c.V.DocumentId,
                DocumentCode = c.V.DocumentCode, VersionLabel = c.Info.Label, Action = action, HoldIds = [.. holds], SnapshotId = snapshot, At = clock.UtcNow });
            await db.SaveChangesAsync(t);
        }, ct);
        foreach (var f in orphanFiles) await files.DeleteAsync(f, "retention_purge", ct);
    }

    /// <summary>The periods in force are copied when they change, so every purge can be explained later (§5).</summary>
    private async Task<Guid> SnapshotAsync(string typeCode, int archive, int purge, CancellationToken ct)
    {
        var last = await db.Snapshots.AsNoTracking().Where(s => s.TypeCode == typeCode).OrderByDescending(s => s.EffectiveFrom).FirstOrDefaultAsync(ct);
        if (last is not null && last.ArchiveAfterMonths == archive && last.PurgeAfterMonths == purge) return last.Id;
        var row = new RetentionPolicySnapshot { Id = Guid.CreateVersion7(), TypeCode = typeCode, ArchiveAfterMonths = archive, PurgeAfterMonths = purge, EffectiveFrom = clock.UtcNow };
        await uow.ExecuteAsync(async c => { db.Snapshots.Add(row); await db.SaveChangesAsync(c); }, ct);
        return row.Id;
    }

    public async Task<IReadOnlyList<RetentionActionDto>> ActionsAsync(string? document, CancellationToken ct)
    {
        if (!access.CanSeeRetention) throw new EpmsProblemException(403, "forbidden");
        var q = db.Actions.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(document)) q = q.Where(a => a.DocumentCode == document.Trim().ToUpperInvariant());
        return (await q.OrderByDescending(a => a.At).Take(500).ToListAsync(ct))
            .Select(a => new RetentionActionDto(a.Id, a.JobRunId, a.VersionId, a.DocumentId, a.DocumentCode, a.VersionLabel, a.Action, a.HoldIds, a.At)).ToList();
    }

    // ── Legal holds ────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<HoldListResult> HoldsAsync(string? status, CancellationToken ct)
    {
        if (!access.CanSeeRetention) throw new EpmsProblemException(403, "forbidden");
        await calendar.GetAsync(ct);
        var all = await db.Holds.AsNoTracking().OrderByDescending(h => h.PlacedAt).ToListAsync(ct);
        // Items preserved: every version in scope that still has its content (the hold stops archiving and purging for all of them).
        var preserved = (await CandidatesAsync(ct, all: true)).Where(c => !c.V.Purged).ToList();
        int Held(LegalHold h) => preserved.Count(c => RetentionRules.MatchingHolds(c.V, [new HoldScope(h.Id, h.ScopeType, h.ScopeRef)]).Count > 0);
        var active = all.Where(h => h.Active).Select(h => new HoldScope(h.Id, h.ScopeType, h.ScopeRef)).ToList();
        var since = clock.UtcNow - ReviewDefaults.HoldSkippedWindow;
        var skipped = await db.Actions.AsNoTracking().CountAsync(a => a.Action == RetentionActions.SkippedHold && a.At >= since, ct);
        var yearStart = new DateTimeOffset(calendar.Today.Year, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var kpis = new HoldKpis(active.Count, preserved.Count(c => RetentionRules.MatchingHolds(c.V, active).Count > 0), skipped,
            all.Count(h => h.ReleasedAt >= yearStart));
        IEnumerable<LegalHold> rows = status switch { "active" => all.Where(h => h.Active), "released" => all.Where(h => !h.Active), _ => all };
        var people = (await users.GetManyAsync([.. all.Select(h => h.PlacedBy).Concat(all.Where(h => h.ReleasedBy is not null).Select(h => h.ReleasedBy!.Value)).Distinct()], ct))
            .ToDictionary(u => u.Id, u => new ReviewPerson(u.Id, u.NameEn, u.NameAr, u.Initials, u.AvatarColor));
        var names = await ScopeNamesAsync(all, ct);
        return new HoldListResult([.. rows.Select(h => Dto(h, people, names, Held(h)))], kpis, access.CanHold);
    }

    public async Task<HoldDto> PlaceAsync(PlaceHoldRequest r, CancellationToken ct)
    {
        if (!access.CanHold) throw new EpmsProblemException(403, "forbidden");
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(r.NameEn) || r.NameEn.Trim().Length is < 3 or > 200) errors["nameEn"] = ["hold_name_invalid"];
        if (r.NameAr is { Length: > 200 }) errors["nameAr"] = ["hold_name_invalid"];
        if (r.MatterRef is { Length: > 100 }) errors["matterRef"] = ["hold_matter_invalid"];
        if (r.ScopeType is null || !HoldScopes.All.Contains(r.ScopeType)) errors["scopeType"] = ["hold_scope_invalid"];
        if (string.IsNullOrWhiteSpace(r.Reason) || r.Reason.Trim().Length < MinReasonLength) errors["reason"] = ["hold_reason_required"];
        else if (r.Reason.Length > ReviewDefaults.NotesMax) errors["reason"] = ["review_notes_too_long"];
        string? scopeRef = null;
        if (r.ScopeType is HoldScopes.Document or HoldScopes.DocumentType or HoldScopes.OrgUnit)
        {
            scopeRef = r.ScopeRef?.Trim().ToUpperInvariant();
            var known = scopeRef is not null && r.ScopeType switch
            {
                HoldScopes.Document => await docs.GetByCodeAsync(scopeRef, ct) is not null,
                HoldScopes.DocumentType => await types.GetAsync(scopeRef, ct) is not null,
                _ => await org.GetUnitAsync(scopeRef, ct) is not null,
            };
            if (!known) errors["scopeRef"] = ["hold_scope_ref_invalid"];
        }
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        var hold = new LegalHold { Id = Guid.CreateVersion7(), NameEn = r.NameEn!.Trim(), NameAr = string.IsNullOrWhiteSpace(r.NameAr) ? null : r.NameAr.Trim(),
            MatterRef = string.IsNullOrWhiteSpace(r.MatterRef) ? null : r.MatterRef.Trim(), ScopeType = r.ScopeType!, ScopeRef = scopeRef,
            Reason = r.Reason!.Trim(), PlacedBy = access.Me, PlacedAt = clock.UtcNow };
        await uow.ExecuteAsync(async c =>
        {
            db.Holds.Add(hold);
            await db.SaveChangesAsync(c);
            audit.Record("legal_hold.placed", "rev.legal_hold", hold.Id.ToString(), after: new { hold.NameEn, hold.ScopeType, hold.ScopeRef, hold.Reason, hold.MatterRef });
        }, ct);
        return await GetAsync(hold.Id, ct);
    }

    public async Task<HoldDto> ReleaseAsync(Guid id, ReleaseHoldRequest r, CancellationToken ct)
    {
        if (!access.CanHold) throw new EpmsProblemException(403, "forbidden");
        if (string.IsNullOrWhiteSpace(r.Reason) || r.Reason.Trim().Length < MinReasonLength)
            throw new ValidationFailedException(new Dictionary<string, string[]> { ["reason"] = ["hold_reason_required"] });
        await uow.ExecuteAsync(async c =>
        {
            var hold = await db.Holds.FirstOrDefaultAsync(h => h.Id == id, c) ?? throw new NotFoundException("legal_hold_not_found");
            if (hold.ReleasedAt is not null) throw new EpmsProblemException(409, "legal_hold_released");
            hold.ReleasedAt = clock.UtcNow; hold.ReleasedBy = access.Me; hold.ReleaseReason = r.Reason.Trim();
            await db.SaveChangesAsync(c);
            audit.Record("legal_hold.released", "rev.legal_hold", hold.Id.ToString(), new { active = true }, new { active = false, reason = hold.ReleaseReason });
        }, ct);
        return await GetAsync(id, ct);
    }

    private async Task<HoldDto> GetAsync(Guid id, CancellationToken ct)
    {
        var list = await HoldsAsync(null, ct);
        return list.Items.First(h => h.Id == id);
    }

    public async Task<bool> IsUnderLegalHoldAsync(Guid documentId, CancellationToken ct)
    {
        var d = await docs.GetAsync(documentId, ct);
        if (d is null) return false;
        var v = new RetentionCandidate(Guid.Empty, d.Id, d.Code, d.TypeCode, d.DepartmentCode, d.Status, null, null, false, false);
        return RetentionRules.MatchingHolds(v, await ActiveHoldsAsync(ct)).Count > 0;
    }

    private async Task<Dictionary<(string, string), (string En, string? Ar)>> ScopeNamesAsync(IEnumerable<LegalHold> holds, CancellationToken ct)
    {
        var names = new Dictionary<(string, string), (string, string?)>();
        var typeList = await types.ListAsync(true, ct);
        var units = await org.UnitsAsync(ct);
        foreach (var h in holds.Where(h => h.ScopeRef is not null))
        {
            var key = (h.ScopeType, h.ScopeRef!);
            if (names.ContainsKey(key)) continue;
            names[key] = h.ScopeType switch
            {
                HoldScopes.DocumentType when typeList.FirstOrDefault(t => t.Code == h.ScopeRef) is { } t => (t.NameEn, t.NameAr),
                HoldScopes.OrgUnit when units.FirstOrDefault(u => u.Code == h.ScopeRef) is { } u => (u.NameEn, u.NameAr),
                HoldScopes.Document when await docs.GetByCodeAsync(h.ScopeRef!, ct) is { } d => (d.Title("en"), d.TitleAr),
                _ => (h.ScopeRef!, null),
            };
        }
        return names;
    }

    private static HoldDto Dto(LegalHold h, IReadOnlyDictionary<Guid, ReviewPerson> people, Dictionary<(string, string), (string En, string? Ar)> names, int held)
    {
        var name = h.ScopeRef is null ? default : names.GetValueOrDefault((h.ScopeType, h.ScopeRef));
        return new HoldDto(h.Id, h.NameEn, h.NameAr, h.MatterRef, h.ScopeType, h.ScopeRef, name.En, name.Ar, h.Reason, people.GetValueOrDefault(h.PlacedBy),
            h.PlacedAt, h.ReleasedBy is { } by ? people.GetValueOrDefault(by) : null, h.ReleasedAt, h.ReleaseReason, held, h.Active);
    }
}

/// <summary>Hourly; acts in the tenant's 02:00 hour (nightly, tenant time).</summary>
internal sealed class RevRetentionJob(RetentionService s, ITenantCalendar calendar, IClock clock) : ITenantJob
{
    public const int RunHour = 2;

    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        await calendar.GetAsync(ct);
        if (TimeZoneInfo.ConvertTime(clock.UtcNow, calendar.TimeZone).Hour != RunHour) return;
        await s.RunAsync(dryRun: false, ct);
    }
}
