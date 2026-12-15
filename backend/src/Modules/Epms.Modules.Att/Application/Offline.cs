using System.Globalization;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Imports;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Att.Domain;
using Epms.Modules.Att.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Att.Application;

public sealed record OfflineRequest(Guid UserId, Guid DocumentId, Guid? VersionId, string Language, DateOnly SignedOn, Guid? EvidenceFileId, string? Note);

/// <summary>
/// Offline attestation (ATT-12): a signed paper form recorded by an administrator. The evidence file must be scanned clean first. The request is
/// completed (an open one is closed, otherwise a new completed row is written), flagged offline, with the recorder and the file linked.
/// </summary>
internal sealed class OfflineService(AttDbContext db, IUnitOfWork uow, ICurrentUser me, IPermissionService permissions, ITenantCalendar calendar,
    IFileService files, IDocumentCatalogue docs, IVersionQueries versions, IUserDirectory users, IAuditWriter audit, IOutbox outbox, Statements statements,
    IDocumentTypeCatalogue types)
{
    public async Task<Guid> RecordAsync(OfflineRequest body, CancellationToken ct, bool fromImport = false)
    {
        if (!fromImport) permissions.Require(AttPermissions.ManageCampaigns);
        var language = body.Language is "ar" or "en" ? body.Language : throw new EpmsProblemException(422, "language_invalid");
        await calendar.GetAsync(ct);
        if (body.SignedOn > calendar.Today) throw new EpmsProblemException(422, "signed_on_future");
        if (!fromImport)
        {
            if (body.EvidenceFileId is not { } fileId) throw new EpmsProblemException(422, "evidence_required");
            var f = await files.GetAsync(fileId, ct) ?? throw new EpmsProblemException(422, "evidence_required");
            if (f.Status != FileStatus.Clean) throw new EpmsProblemException(422, "evidence_not_clean");
        }
        var person = await users.GetAsync(body.UserId, ct) ?? throw new NotFoundException("user_not_found");
        var d = await docs.GetAsync(body.DocumentId, ct) ?? throw new NotFoundException("document_not_found");
        var v = body.VersionId is { } vid ? await versions.GetAsync(vid, ct) : await versions.GetPublishedAsync(d.Id, ct);
        if (v is null || v.DocumentId != d.Id) throw new EpmsProblemException(422, "version_invalid");
        var label = v.DisplayLabel;
        var signedAt = AttDates.EndOfDay(body.SignedOn, calendar.TimeZone).AddHours(-11);
        var recorder = me.Id();
        var retention = (await types.GetAsync(d.TypeCode, ct))?.RetentionYears ?? 7;
        return await uow.ExecuteAsync(async c =>
        {
            if (await db.Attestations.AnyAsync(a => a.UserId == person.Id && a.VersionId == v.Id && a.Status == AttStatuses.Completed, c))
                throw new EpmsProblemException(409, "already_acknowledged");
            var a = await db.Attestations.FirstOrDefaultAsync(x => x.UserId == person.Id && x.DocumentId == d.Id && AttStatuses.Open.Contains(x.Status), c);
            if (a is null || a.VersionId != v.Id)
            {
                a = new Attestation { Id = Guid.CreateVersion7(), UserId = person.Id, DocumentId = d.Id, VersionId = v.Id, VersionLabel = label, AssignedAt = signedAt,
                    DueAt = signedAt, Source = AttSources.Offline };
                db.Attestations.Add(a);
            }
            var text = await statements.RenderAsync(d, label, language, c);
            a.Status = AttStatuses.Completed; a.CompletedAt = signedAt; a.Language = language; a.Offline = true; a.OfflineEvidenceFileId = body.EvidenceFileId;
            a.OfflineRecordedBy = recorder; a.OfflineNote = body.Note?.Trim() is { Length: > 0 } n ? n[..Math.Min(n.Length, 1000)] : null;
            a.StatementText = text; a.StatementHash = AttStatement.Hash(text); a.Late = signedAt > a.DueAt; a.RetainUntil = AttDates.RetainUntil(signedAt, retention);
            await db.SaveChangesAsync(c);
            audit.Record("att.attestation.offline_recorded", "att.attestation", a.Id.ToString(), null,
                new { user = person.Email, document = d.Code, version = label, language, signedOn = body.SignedOn, file = body.EvidenceFileId });
            outbox.Publish(new AttOfflineRecorded(a.Id, a.UserId, a.DocumentId, a.VersionId, body.EvidenceFileId ?? Guid.Empty));
            outbox.Publish(new AttCompleted(a.Id, a.UserId, a.DocumentId, a.VersionId, language, a.Late, true));
            return a.Id;
        }, ct);
    }
}

/// <summary>Bulk offline attestations from Excel/CSV (SDC-24): one row per signed form; the evidence reference is kept in the note.</summary>
internal sealed class OfflineImporter(OfflineService offline, AttDbContext db, IUserDirectory users, IDocumentCatalogue docs, IVersionQueries versions) : IImporter
{
    public string Key => "att.offline";
    public string LabelEn => "Offline acknowledgments";
    public string LabelAr => "الإقرارات الورقية";
    public string Permission => AttPermissions.ManageCampaigns;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("user_email", "User e-mail", "بريد المستخدم", true, ImportFieldType.Email, "sara.alqahtani@nour.example", 254),
        new ImportField("document_code", "Document ID", "معرّف الوثيقة", true, ImportFieldType.Text, "POL-HR-0003", 40),
        new ImportField("version", "Version", "الإصدار", false, ImportFieldType.Text, "4.0", 20),
        new ImportField("language", "Language (en/ar)", "اللغة (en/ar)", true, ImportFieldType.Text, "ar", 2),
        new ImportField("signed_on", "Date signed", "تاريخ التوقيع", true, ImportFieldType.Date, "2026-11-30"),
        new ImportField("evidence_reference", "Evidence reference", "مرجع الدليل", true, ImportFieldType.Text, "HR-FILE-2026-118", 200),
    ]);

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        if (row.Get("language") is { } l && l is not ("en" or "ar")) errors.Add(new RowError("language", "language_invalid", "Use en or ar.", "استخدم en أو ar."));
        if (DateOnly.TryParse(row.Get("signed_on"), CultureInfo.InvariantCulture, out var d) && d > DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1)))
            errors.Add(new RowError("signed_on", "signed_on_future", "The date is in the future.", "التاريخ في المستقبل."));
        return errors;
    }

    public string NaturalKey(ImportRow row) => $"{row.Get("user_email")?.ToLowerInvariant()}|{row.Get("document_code")?.ToUpperInvariant()}|{row.Get("version")}";

    private async Task<(Guid? User, Guid? Doc, Guid? Version)> ResolveAsync(ImportRow row, CancellationToken ct)
    {
        var email = row.Get("user_email")!;
        var user = (await users.FindAsync(email, 5, ct)).FirstOrDefault(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase));
        var d = await docs.GetByCodeAsync(row.Get("document_code")!.ToUpperInvariant(), ct);
        Guid? v = null;
        if (d is not null)
        {
            var label = row.Get("version");
            v = label is null ? (await versions.GetPublishedAsync(d.Id, ct))?.Id
                : (await versions.ListAsync(d.Id, ct)).FirstOrDefault(x => x.DisplayLabel.TrimStart('v') == label.TrimStart('v'))?.Id;
        }
        return (user?.Id, d?.Id, v);
    }

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<string, RowOutcome>();
        foreach (var row in rows)
        {
            var (u, _, v) = await ResolveAsync(row, ct);
            var done = u is not null && v is not null && await db.Attestations.AnyAsync(a => a.UserId == u && a.VersionId == v && a.Status == AttStatuses.Completed, ct);
            result[NaturalKey(row)] = done ? RowOutcome.Unchanged : RowOutcome.Create;
        }
        return result;
    }

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        int created = 0, unchanged = 0;
        foreach (var row in chunk)
        {
            var (u, d, v) = await ResolveAsync(row, ct);
            if (u is null || d is null || v is null) throw new EpmsProblemException(422, "import_reference_not_found");
            if (await db.Attestations.AnyAsync(a => a.UserId == u && a.VersionId == v && a.Status == AttStatuses.Completed, ct)) { unchanged++; continue; }
            await offline.RecordAsync(new OfflineRequest(u.Value, d.Value, v, row.Get("language")!, DateOnly.Parse(row.Get("signed_on")!, CultureInfo.InvariantCulture),
                null, $"{row.Get("evidence_reference")}"), ct, fromImport: true);
            created++;
        }
        return new ImportApplyResult(created, 0, unchanged);
    }
}

/// <summary><see cref="IAttestationReader"/> for M12, M15, M17, M18 and M21 (not scoped: callers apply their own permission checks).</summary>
internal sealed class AttestationReader(AttDbContext db, IClock clock, IUserDirectory users) : IAttestationReader
{
    private static AttestationStatusRow Row(Attestation a) => new(a.Id, a.UserId, a.DocumentId, a.VersionId, a.VersionLabel, a.Status, a.AssignedAt, a.DueAt,
        a.CompletedAt, a.Language, a.Offline, a.CampaignId);

    public async Task<IReadOnlyList<AttestationStatusRow>> OpenForUserAsync(Guid userId, CancellationToken ct) =>
        (await db.Attestations.AsNoTracking().Where(a => a.UserId == userId && AttStatuses.Open.Contains(a.Status)).OrderBy(a => a.DueAt).ToListAsync(ct)).Select(Row).ToList();

    public async Task<AttestationStatusRow?> LatestAsync(Guid userId, Guid documentId, CancellationToken ct) =>
        (await db.Attestations.AsNoTracking().Where(a => a.UserId == userId && a.DocumentId == documentId).OrderByDescending(a => a.AssignedAt).FirstOrDefaultAsync(ct))
        is { } a ? Row(a) : null;

    private AttestationRollup Rollup(IReadOnlyCollection<(string Status, DateTimeOffset Due)> rows)
    {
        var now = clock.UtcNow;
        var completed = rows.Count(r => r.Status == AttStatuses.Completed);
        var open = rows.Count(r => AttStatuses.IsOpen(r.Status));
        return new AttestationRollup(completed + open, completed, open, rows.Count(r => AttStatuses.IsOpen(r.Status) && r.Due < now),
            rows.Count(r => r.Status == AttStatuses.Declined), AttFunnel.Pct(completed, completed + open));
    }

    public async Task<AttestationRollup> RollupForDocumentAsync(Guid documentId, CancellationToken ct) =>
        Rollup((await db.Attestations.AsNoTracking().Where(a => a.DocumentId == documentId).Select(a => new { a.Status, a.DueAt }).ToListAsync(ct))
            .Select(a => (a.Status, a.DueAt)).ToList());

    public async Task<IReadOnlyDictionary<string, AttestationRollup>> RollupByOrgUnitAsync(CancellationToken ct)
    {
        var units = (await users.PeopleAsync(null, ct)).ToDictionary(p => p.Id, p => p.OrgUnitCode ?? "");
        var rows = await db.Attestations.AsNoTracking().Where(a => a.Status != AttStatuses.Cancelled).Select(a => new { a.UserId, a.Status, a.DueAt }).ToListAsync(ct);
        return rows.GroupBy(r => units.GetValueOrDefault(r.UserId, "")).ToDictionary(g => g.Key, g => Rollup(g.Select(r => (r.Status, r.DueAt)).ToList()));
    }

    public async Task<IReadOnlyList<CampaignSummary>> CampaignsAsync(CancellationToken ct)
    {
        var list = await db.Campaigns.AsNoTracking().OrderByDescending(c => c.StartsOn).ToListAsync(ct);
        var result = new List<CampaignSummary>();
        foreach (var c in list)
        {
            var rows = (await db.Attestations.AsNoTracking().Where(a => a.CampaignId == c.Id && a.Status != AttStatuses.Cancelled).Select(a => new { a.Status, a.DueAt, a.UserId })
                .ToListAsync(ct));
            var docsCount = await db.CampaignItems.CountAsync(i => i.CampaignId == c.Id, ct);
            result.Add(new CampaignSummary(c.Id, c.NameEn, c.NameAr, c.Status, c.Kind, docsCount, rows.Select(r => r.UserId).Distinct().Count(), c.StartsOn, c.DueOn,
                c.RollingDays, Rollup(rows.Select(r => (r.Status, r.DueAt)).ToList())));
        }
        return result;
    }

    public async Task<IReadOnlyList<AttestationStatusRow>> LatestPerDocumentForUserAsync(Guid userId, CancellationToken ct) =>
        (await db.Attestations.AsNoTracking().Where(a => a.UserId == userId && a.Status != AttStatuses.Cancelled).ToListAsync(ct))
            .GroupBy(a => a.DocumentId).Select(g => Row(g.OrderByDescending(a => a.AssignedAt).First())).OrderBy(r => r.DueAt).ToList();

    public Task<int> CompletedSinceAsync(Guid userId, DateTimeOffset since, CancellationToken ct) =>
        db.Attestations.AsNoTracking().CountAsync(a => a.UserId == userId && a.Status == AttStatuses.Completed && a.CompletedAt >= since, ct);

    public async Task<IReadOnlyList<UserCampaignProgress>> CampaignsForUserAsync(Guid userId, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var rows = await (from a in db.Attestations.AsNoTracking()
                          join c in db.Campaigns.AsNoTracking() on a.CampaignId equals c.Id
                          where a.UserId == userId && a.Status != AttStatuses.Cancelled && c.Status == CampaignStatuses.Active
                          select new { c.Id, c.NameEn, c.NameAr, a.Status, a.DueAt }).ToListAsync(ct);
        return rows.GroupBy(r => r.Id).Select(g =>
        {
            var open = g.Where(r => AttStatuses.IsOpen(r.Status)).ToList();
            var due = open.Count > 0 ? open.Min(r => r.DueAt) : g.Max(r => r.DueAt);
            return new UserCampaignProgress(g.Key, g.First().NameEn, g.First().NameAr, g.Count(r => r.Status == AttStatuses.Completed), g.Count(), due,
                open.Any(r => r.DueAt < now));
        }).OrderBy(p => p.Due).ToList();
    }

    public async Task<IReadOnlyList<AttestationStatusRow>> ListForReportingAsync(Guid? documentId, IReadOnlyCollection<Guid>? attestationIds, CancellationToken ct)
    {
        var q = db.Attestations.AsNoTracking();
        if (documentId is { } d) q = q.Where(a => a.DocumentId == d);
        if (attestationIds is not null) { var ids = attestationIds.ToArray(); q = q.Where(a => ids.Contains(a.Id)); }
        return (await q.ToListAsync(ct)).Select(Row).ToList();
    }

    public async Task<AttestationRollup> RollupForUsersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        if (userIds.Count == 0) return new AttestationRollup(0, 0, 0, 0, 0, 0);
        var ids = userIds.ToArray();
        return Rollup((await db.Attestations.AsNoTracking().Where(a => ids.Contains(a.UserId) && a.Status != AttStatuses.Cancelled)
            .Select(a => new { a.Status, a.DueAt }).ToListAsync(ct)).Select(a => (a.Status, a.DueAt)).ToList());
    }
}
