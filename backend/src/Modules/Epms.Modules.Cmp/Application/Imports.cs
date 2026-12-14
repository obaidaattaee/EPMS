using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Imports;
using Epms.Kernel.Notifications;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Cmp.Contracts;
using Epms.Modules.Cmp.Domain;
using Epms.Modules.Cmp.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Cmp.Application;

public static class ImportModes
{
    public const string New = "new";
    public const string Update = "update";
    public const string Version = "version";
    public static bool Valid(string? m) => m is New or Update or Version;
}

public sealed record StartImportRequest(Guid? FileId, string? Format, string? Mode, Guid? TargetFrameworkId);
public sealed record SaveImportRequest(string? NameEn, string? NameAr, string? Short, string? Version, string? AuthorityEn, string? AuthorityAr, string? Kind,
    string? Color);
public sealed record ChangeSummary(int Added, int Changed, int Removed, string? FromVersion);
public sealed record ImportJobDto(Guid Id, string Format, string Mode, string FileName, string Status, IReadOnlyList<string> Headers,
    IReadOnlyDictionary<string, string?>? ColumnMap, IReadOnlyDictionary<string, string?>? Suggested, int Rows, Guid? TargetFrameworkId, string? TargetName,
    ValidationReport? Report, ChangeSummary? Changes, string? SuggestedName, string? SuggestedVersion, Guid? ResultFrameworkId, int? SavedControls, int? SavedDomains);

internal sealed record JobState(string Mode, string? OscalTitle, string? OscalVersion, ValidationReport? Report, ChangeSummary? Changes, int? SavedControls,
    int? SavedDomains, Dictionary<string, string?>? Suggested);

/// <summary>The framework import wizard (CMP-02, CMP-07): Upload → Map columns → Validate &amp; preview → Save. Nothing is written to the
/// framework until Save; the job keeps the report for audit. The file goes through the kernel scan first (SDC-12).</summary>
internal sealed class ImportService(CmpDbContext db, CmpAccess access, IFileService files, CoverageService coverage, TagSync tags, IUnitOfWork uow,
    IAuditWriter audit, IOutbox outbox, IClock clock, IDocumentCatalogue docs, INotifier notifier, IUserDirectory users, ITenantContext tenant)
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    private static JobState State(ImportJob j) => j.Report is null ? new JobState(ImportModes.New, null, null, null, null, null, null, null)
        : JsonSerializer.Deserialize<JobState>(j.Report, Json)!;

    private static void Save(ImportJob j, JobState s) => j.Report = JsonSerializer.Serialize(s, Json);

    private async Task<ImportJobDto> DtoAsync(ImportJob j, CancellationToken ct, int? rows = null)
    {
        var s = State(j);
        string? target = null;
        if (j.TargetFrameworkId is { } t)
            target = await db.Frameworks.AsNoTracking().Where(f => f.Id == t).Select(f => (f.NameEn ?? f.NameAr) + " · v" + f.Version).FirstOrDefaultAsync(ct);
        var map = j.ColumnMap is null ? null : JsonSerializer.Deserialize<Dictionary<string, string?>>(j.ColumnMap, Json);
        return new ImportJobDto(j.Id, j.Format, s.Mode, j.FileName, j.Status, j.Headers, map, s.Suggested, rows ?? s.Report?.Total ?? 0, j.TargetFrameworkId, target,
            s.Report, s.Changes, s.OscalTitle, s.OscalVersion, j.ResultFrameworkId, s.SavedControls, s.SavedDomains);
    }

    private async Task<byte[]> ReadAsync(Guid fileId, CancellationToken ct)
    {
        var info = await files.GetOwnUploadAsync(fileId, ct) ?? throw new NotFoundException("file_not_found");
        if (info.Status == "rejected") throw new EpmsProblemException(422, "file_rejected");
        if (info.Status != "clean") throw new EpmsProblemException(409, "file_not_scanned");
        var (stream, _, _) = await files.OpenReadAsync(fileId, ct);
        await using (stream)
        {
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, ct);
            return ms.ToArray();
        }
    }

    private static ParsedFile Tabulate(byte[] bytes, string format)
    {
        try { return ImportRules.Split(Tabular.Read(bytes, format == "csv" ? "file.csv" : "file.xlsx")); }
        catch (Exception e) when (e is not OperationCanceledException) { throw new EpmsProblemException(422, "file_unreadable"); }
    }

    private static OscalCatalog Oscal(byte[] bytes)
    {
        try { return OscalParser.Parse(bytes); }
        catch (Exception e) when (e is not OperationCanceledException) { throw new EpmsProblemException(422, "not_oscal_catalog"); }
    }

    public Task<ImportJobDto> StartAsync(StartImportRequest r, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            access.RequireManage();
            var errors = new Dictionary<string, string[]>();
            if (r.FileId is null) errors["fileId"] = ["required"];
            if (r.Format is not ("xlsx" or "csv" or "oscal")) errors["format"] = ["invalid"];
            var mode = r.Mode ?? (r.TargetFrameworkId is null ? ImportModes.New : ImportModes.Version);
            if (!ImportModes.Valid(mode)) errors["mode"] = ["invalid"];
            if (mode != ImportModes.New && r.TargetFrameworkId is null) errors["targetFrameworkId"] = ["required"];
            if (errors.Count > 0) throw new ValidationFailedException(errors);
            if (r.TargetFrameworkId is { } t && !await db.Frameworks.AnyAsync(f => f.Id == t && f.SupersededById == null, c))
                throw new NotFoundException("framework_not_found");
            var info = await files.GetOwnUploadAsync(r.FileId!.Value, c) ?? throw new NotFoundException("file_not_found");
            var bytes = await ReadAsync(info.Id, c);
            var job = new ImportJob
            {
                Id = Guid.CreateVersion7(), FileId = info.Id, FileName = info.Name, Format = r.Format!, TargetFrameworkId = mode == ImportModes.New ? null : r.TargetFrameworkId,
                CreatedBy = access.Me, CreatedAt = clock.UtcNow,
            };
            int rows;
            if (job.Format == "oscal")
            {
                var cat = Oscal(bytes);
                rows = cat.Controls.Count;
                job.Status = ImportStatuses.Mapped;
                Save(job, new JobState(mode, cat.Title, cat.Version, null, null, null, null, null));
            }
            else
            {
                var file = Tabulate(bytes, job.Format);
                rows = file.Rows.Count;
                job.Headers = [.. file.Headers];
                var suggested = ImportFields.Suggest(file.Headers);
                job.ColumnMap = JsonSerializer.Serialize(suggested, Json);
                job.Status = ImportStatuses.Uploaded;
                Save(job, new JobState(mode, null, null, null, null, null, null, suggested));
            }
            if (rows == 0) throw new EpmsProblemException(422, "file_empty");
            db.ImportJobs.Add(job);
            await db.SaveChangesAsync(c);
            return await DtoAsync(job, c, rows);
        }, ct);

    private async Task<ImportJob> LoadAsync(Guid id, CancellationToken ct)
    {
        access.RequireManage();
        var j = await db.ImportJobs.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("import_not_found");
        if (j.CreatedBy != access.Me) throw new NotFoundException("import_not_found");
        if (j.Status == ImportStatuses.Saved) throw new ConflictException("import_already_saved");
        return j;
    }

    public async Task<ImportJobDto> GetAsync(Guid id, CancellationToken ct)
    {
        access.RequireManage();
        var j = await db.ImportJobs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.CreatedBy == access.Me, ct) ?? throw new NotFoundException("import_not_found");
        return await DtoAsync(j, ct);
    }

    public Task<ImportJobDto> SetColumnsAsync(Guid id, Dictionary<string, string?> map, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            var j = await LoadAsync(id, c);
            if (j.Format == "oscal") throw new ConflictException("oscal_has_fixed_columns");
            var clean = ImportFields.All.ToDictionary(f => f, f => map.TryGetValue(f, out var h) && h is not null && j.Headers.Contains(h) ? h : null);
            var missing = ImportFields.Required.Where(f => clean[f] is null).ToArray();
            if (missing.Length > 0) throw new ValidationFailedException(missing.ToDictionary(f => f, _ => new[] { "required" }));
            if (clean[ImportFields.TitleEn] is null && clean[ImportFields.TitleAr] is null)
                throw new ValidationFailedException(new Dictionary<string, string[]> { [ImportFields.TitleEn] = ["required"] });
            j.ColumnMap = JsonSerializer.Serialize(clean, Json);
            j.Status = ImportStatuses.Mapped;
            await db.SaveChangesAsync(c);
            return await DtoAsync(j, c);
        }, ct);

    private async Task<IReadOnlyList<ParsedControl>> RowsAsync(ImportJob j, CancellationToken ct)
    {
        var bytes = await ReadAsync(j.FileId, ct);
        if (j.Format == "oscal") return Oscal(bytes).Controls;
        var map = JsonSerializer.Deserialize<Dictionary<string, string?>>(j.ColumnMap ?? "{}", Json)!;
        return ImportRules.Apply(Tabulate(bytes, j.Format), map);
    }

    private async Task<List<Control>> TargetControlsAsync(Guid? frameworkId, CancellationToken ct) =>
        frameworkId is { } id ? await db.Controls.AsNoTracking().Where(c => c.FrameworkId == id && c.Status == ControlStatuses.Active).ToListAsync(ct) : [];

    public Task<ImportJobDto> ValidateAsync(Guid id, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            var j = await LoadAsync(id, c);
            if (j.Status == ImportStatuses.Uploaded) throw new ConflictException("columns_not_mapped");
            var s = State(j);
            var rows = await RowsAsync(j, c);
            var target = await TargetControlsAsync(j.TargetFrameworkId, c);
            // Updating in place: codes already in the framework update it. A new version replaces the framework, so nothing is a "duplicate".
            var existing = s.Mode == ImportModes.Update ? target.Select(x => x.Code).ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
            var report = ImportRules.Validate(rows, existing);
            ChangeSummary? changes = null;
            if (s.Mode == ImportModes.Version && report.CanSave)
            {
                var domains = await db.Domains.AsNoTracking().Where(d => d.FrameworkId == j.TargetFrameworkId).ToDictionaryAsync(d => d.Id, c);
                var diff = ChangeLog.Diff(target.Select(x => Snap(x, domains)).ToList(), rows.Select(Snap).ToList());
                var from = await db.Frameworks.AsNoTracking().Where(f => f.Id == j.TargetFrameworkId).Select(f => f.Version).FirstAsync(c);
                changes = new ChangeSummary(diff.Count(d => d.Change == "added"), diff.Count(d => d.Change == "changed"), diff.Count(d => d.Change == "removed"), from);
            }
            j.Status = report.CanSave ? ImportStatuses.Validated : ImportStatuses.Mapped;
            Save(j, s with { Report = report, Changes = changes });
            await db.SaveChangesAsync(c);
            return await DtoAsync(j, c);
        }, ct);

    private static ControlSnapshot Snap(Control c, IReadOnlyDictionary<Guid, FrameworkDomain> domains)
    {
        var d = domains.GetValueOrDefault(c.DomainId);
        return new ControlSnapshot(c.Code, ImportRules.DomainCode(d?.NameEn ?? d?.NameAr ?? d?.Code ?? ""), c.TitleEn, c.TitleAr, c.TextEn, c.TextAr);
    }

    private static ControlSnapshot Snap(ParsedControl r) => new(r.Code!, ImportRules.DomainCode(r.Domain ?? r.DomainAr ?? ""), r.TitleEn, r.TitleAr, r.TextEn, r.TextAr);

    public Task<ImportJobDto> SaveAsync(Guid id, SaveImportRequest r, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            var j = await LoadAsync(id, c);
            var s = State(j);
            if (j.Status != ImportStatuses.Validated || s.Report is not { CanSave: true }) throw new ConflictException("import_not_validated");
            var rows = await RowsAsync(j, c);
            // The file can't change under a job, but validate again so Save never writes rows that wouldn't pass.
            var check = ImportRules.Validate(rows, new HashSet<string>());
            if (!check.CanSave) throw new ConflictException("import_not_validated");
            var now = clock.UtcNow;
            Framework fw;
            Framework? predecessor = null;
            if (s.Mode == ImportModes.Update)
                fw = await db.Frameworks.FirstAsync(f => f.Id == j.TargetFrameworkId, c);
            else
            {
                if (s.Mode == ImportModes.Version) predecessor = await db.Frameworks.FirstAsync(f => f.Id == j.TargetFrameworkId && f.SupersededById == null, c);
                fw = await NewFrameworkAsync(r, s, predecessor, j, now, c);
            }

            var domains = await db.Domains.Where(d => d.FrameworkId == fw.Id).ToListAsync(c);
            var controls = await db.Controls.Where(x => x.FrameworkId == fw.Id).ToListAsync(c);
            var sort = controls.Count == 0 ? 0 : controls.Max(x => x.Sort) + 1;
            int added = 0, updated = 0;
            foreach (var row in rows)
            {
                var name = row.Domain ?? row.DomainAr!;
                var code = ImportRules.DomainCode(name);
                var dom = domains.FirstOrDefault(d => d.Code == code || string.Equals(d.NameEn, row.Domain, StringComparison.OrdinalIgnoreCase)
                    || (row.DomainAr is not null && d.NameAr == row.DomainAr));
                if (dom is null)
                {
                    dom = new FrameworkDomain { Id = Guid.CreateVersion7(), FrameworkId = fw.Id, Code = code, NameEn = row.Domain, NameAr = row.DomainAr, Sort = domains.Count };
                    domains.Add(dom);
                    db.Domains.Add(dom);
                }
                else if (dom.NameAr is null && row.DomainAr is not null) dom.NameAr = row.DomainAr;
                var ctl = controls.FirstOrDefault(x => string.Equals(x.Code, row.Code, StringComparison.OrdinalIgnoreCase));
                if (ctl is null)
                {
                    ctl = new Control { Id = Guid.CreateVersion7(), FrameworkId = fw.Id, Code = row.Code!, Sort = sort++ };
                    controls.Add(ctl);
                    db.Controls.Add(ctl);
                    added++;
                }
                else { ctl.RowVersion++; updated++; }
                ctl.DomainId = dom.Id; ctl.TitleEn = row.TitleEn; ctl.TitleAr = row.TitleAr; ctl.TextEn = row.TextEn; ctl.TextAr = row.TextAr;
                ctl.Status = ControlStatuses.Active;
            }
            await db.SaveChangesAsync(c);

            var impacted = new HashSet<Guid>();
            int changed = 0, removed = 0;
            if (predecessor is not null)
            {
                (changed, removed) = await CarryOverAsync(predecessor, fw, controls, domains, impacted, now, c);
                added = await db.Changes.CountAsync(x => x.FrameworkId == fw.Id && x.Change == "added", c);
            }

            j.Status = ImportStatuses.Saved;
            j.ResultFrameworkId = fw.Id;
            fw.ImportJobId = j.Id;
            fw.ImportedFromFileId = j.FileId;
            Save(j, s with { SavedControls = controls.Count(x => x.Status == ControlStatuses.Active), SavedDomains = domains.Count });
            await db.SaveChangesAsync(c);
            audit.Record("framework.imported", "framework", fw.Id.ToString(), null,
                new { job = j.Id, j.Format, j.FileName, mode = s.Mode, added, updated, changed, removed, predecessor = predecessor?.Id });
            outbox.Publish(new FrameworkImported(fw.Id, predecessor?.Id, added, changed, removed, [.. impacted]));
            await tags.SyncAsync(await (from m in db.Mappings join x in db.Controls on m.ControlId equals x.Id where x.FrameworkId == fw.Id select m.DocumentId)
                .Distinct().ToListAsync(c), c);
            await coverage.RecomputeAsync(c);
            if (impacted.Count > 0) await NotifyOwnersAsync(fw, impacted, c);
            return await DtoAsync(j, c);
        }, ct);

    private async Task<Framework> NewFrameworkAsync(SaveImportRequest r, JobState s, Framework? predecessor, ImportJob j, DateTimeOffset now, CancellationToken ct)
    {
        var nameEn = Texts.Clean(r.NameEn, 200) ?? (predecessor is null ? s.OscalTitle : predecessor.NameEn);
        var nameAr = Texts.Clean(r.NameAr, 200) ?? predecessor?.NameAr;
        var version = Texts.Clean(r.Version, 20) ?? (predecessor is null ? s.OscalVersion : null);
        var errors = new Dictionary<string, string[]>();
        if (nameEn is null && nameAr is null) errors["nameEn"] = ["required"];
        if (version is null) errors["version"] = ["required"];
        if (r.Kind is not null && !FrameworkKinds.Valid(r.Kind)) errors["kind"] = ["invalid"];
        if (r.Color is not null && !FrameworkColors.Valid(r.Color)) errors["color"] = ["invalid"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        var shortCode = Texts.Clean(r.Short, 20) ?? predecessor?.Short ?? FrameworkService.Abbreviate(nameEn ?? nameAr!);
        if (await db.Frameworks.AnyAsync(f => f.Short == shortCode && f.Version == version, ct)) throw new ConflictException("framework_exists");
        var count = await db.Frameworks.CountAsync(f => f.SupersededById == null, ct);
        var fw = new Framework
        {
            Id = Guid.CreateVersion7(), Short = shortCode, NameEn = nameEn, NameAr = nameAr,
            AuthorityEn = Texts.Clean(r.AuthorityEn, 200) ?? predecessor?.AuthorityEn, AuthorityAr = Texts.Clean(r.AuthorityAr, 200) ?? predecessor?.AuthorityAr,
            Version = version!, Kind = r.Kind ?? predecessor?.Kind ?? FrameworkKinds.Regulatory,
            Color = r.Color ?? predecessor?.Color ?? FrameworkColors.Palette[count % FrameworkColors.Palette.Length], Active = predecessor?.Active ?? true,
            PredecessorId = predecessor?.Id, LastPct = predecessor?.LastPct, CreatedBy = access.Me, CreatedAt = now,
        };
        fw.Key = predecessor?.Key ?? fw.Id.ToString("N")[..12];
        db.Frameworks.Add(fw);
        await db.SaveChangesAsync(ct);
        if (predecessor is null) outbox.Publish(new FrameworkCreated(fw.Id, fw.Short, fw.Version, fw.Kind));
        return fw;
    }

    /// <summary>CMP-07: the change log against the predecessor, mappings and equivalences carried to the new controls for codes that remain,
    /// and the predecessor superseded (kept for the record, out of every list and count).</summary>
    private async Task<(int Changed, int Removed)> CarryOverAsync(Framework predecessor, Framework fw, List<Control> controls, List<FrameworkDomain> domains,
        HashSet<Guid> impacted, DateTimeOffset now, CancellationToken ct)
    {
        var oldControls = await db.Controls.Where(x => x.FrameworkId == predecessor.Id && x.Status == ControlStatuses.Active).ToListAsync(ct);
        var oldDomains = await db.Domains.AsNoTracking().Where(d => d.FrameworkId == predecessor.Id).ToDictionaryAsync(d => d.Id, ct);
        var newDomains = domains.ToDictionary(d => d.Id);
        var diff = ChangeLog.Diff(oldControls.Select(x => Snap(x, oldDomains)).ToList(), controls.Select(x => Snap(x, newDomains)).ToList());
        var oldByCode = oldControls.ToDictionary(x => x.Code, StringComparer.OrdinalIgnoreCase);
        var newByCode = controls.ToDictionary(x => x.Code, StringComparer.OrdinalIgnoreCase);
        var oldIds = oldControls.Select(x => x.Id).ToList();
        var oldMappings = await db.Mappings.AsNoTracking().Where(m => oldIds.Contains(m.ControlId)).ToListAsync(ct);
        foreach (var d in diff)
        {
            var docIds = d.Change == "added" ? [] : oldMappings.Where(m => m.ControlId == oldByCode[d.Code].Id).Select(m => m.DocumentId).Distinct().ToArray();
            foreach (var id in docIds) impacted.Add(id);
            var snap = d.After ?? d.Before!;
            db.Changes.Add(new FrameworkChange
            {
                Id = Guid.CreateVersion7(), FrameworkId = fw.Id, PredecessorId = predecessor.Id, Change = d.Change, ControlCode = d.Code, TitleEn = snap.TitleEn,
                TitleAr = snap.TitleAr, Diff = JsonSerializer.Serialize(d.Diff, Json), ImpactedDocumentIds = docIds, CreatedAt = now,
            });
        }
        foreach (var m in oldMappings)
        {
            var code = oldControls.First(x => x.Id == m.ControlId).Code;
            if (!newByCode.TryGetValue(code, out var target)) continue;
            db.Mappings.Add(new Mapping
            {
                Id = Guid.CreateVersion7(), ControlId = target.Id, DocumentId = m.DocumentId, ClauseStableKey = m.ClauseStableKey, ClauseNumber = m.ClauseNumber,
                Coverage = m.Coverage, MappedBy = m.MappedBy, MappedAt = m.MappedAt, AiSuggested = m.AiSuggested, SuggestionId = m.SuggestionId, Note = m.Note,
                ExternalRefs = m.ExternalRefs,
            });
        }
        var equivalences = await db.Equivalences.Where(e => oldIds.Contains(e.ControlA) || oldIds.Contains(e.ControlB)).ToListAsync(ct);
        foreach (var e in equivalences)
        {
            Guid? Map(Guid id) => oldIds.Contains(id) ? (newByCode.TryGetValue(oldControls.First(x => x.Id == id).Code, out var t) ? t.Id : null) : id;
            if (Map(e.ControlA) is { } a && Map(e.ControlB) is { } b) { e.ControlA = a; e.ControlB = b; }
        }
        var tracked = await db.Frameworks.FirstAsync(f => f.Id == predecessor.Id, ct);
        tracked.SupersededById = fw.Id;
        tracked.RowVersion++;
        await db.SaveChangesAsync(ct);
        return (diff.Count(d => d.Change == "changed"), diff.Count(d => d.Change == "removed"));
    }

    private async Task NotifyOwnersAsync(Framework fw, IReadOnlyCollection<Guid> documentIds, CancellationToken ct)
    {
        var changes = await db.Changes.AsNoTracking().Where(x => x.FrameworkId == fw.Id).ToListAsync(ct);
        var list = await docs.GetManyAsync(documentIds.ToList(), ct);
        var fallback = tenant.Tenant?.DefaultLanguage == "ar" ? "ar" : "en";
        var owners = (await users.GetManyAsync(list.Select(d => d.OwnerId).Distinct().ToList(), ct)).ToDictionary(u => u.Id);
        foreach (var d in list)
        {
            var lang = owners.TryGetValue(d.OwnerId, out var o) && o.PreferredLanguage is "ar" or "en" ? o.PreferredLanguage! : fallback;
            var count = changes.Count(x => x.ImpactedDocumentIds.Contains(d.Id));
            await notifier.RaiseAsync(new NotificationRequest("framework.version_imported", [d.OwnerId], new NotificationObject("document", d.Code, null),
                new Dictionary<string, string>
                {
                    ["document.title"] = d.Title(lang), ["document.id"] = d.Code, ["framework.name"] = fw.Name(lang), ["framework.version"] = "v" + fw.Version,
                    ["change_count"] = count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                }, $"framework.version_imported:{fw.Id}:{d.Id}"), ct);
        }
    }

    /// <summary>The downloadable template (EN or AR headers, one sample row, marked as a sample).</summary>
    public static byte[] Template(string lang)
    {
        var ar = lang == "ar";
        string?[] header = ar
            ? ["رمز الضابط", "المجال", "المجال (عربي)", "العنوان (إنجليزي)", "العنوان (عربي)", "نص المتطلب (إنجليزي)", "نص المتطلب (عربي)"]
            : ["Control code", "Domain", "Domain (Arabic)", "Title (English)", "Title (Arabic)", "Requirement text", "Requirement text (Arabic)"];
        string?[] sample = ["GOV-1", "Governance", "الحوكمة", "Sample control title", "عنوان ضابط نموذجي", "Sample requirement text (replace with your own).",
            "نص متطلب نموذجي (استبدله بنصك)."];
        return Tabular.WriteXlsx(ar ? "الضوابط" : "Controls", [header, sample], 1, ar);
    }
}
