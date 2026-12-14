using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Imports;
using Epms.Kernel.Time;
using Epms.Modules.Cmp.Contracts;
using Epms.Modules.Cmp.Domain;
using Epms.Modules.Cmp.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Cmp.Application;

/// <summary>
/// Framework controls through the Import center (SDC-24, <c>cmp.frameworks</c>): rows name an existing current framework by its short code;
/// unknown domains are created, codes that exist are updated. The guided wizard (new frameworks, new versions, OSCAL) is /frameworks/import.
/// </summary>
internal sealed class FrameworkImporter(CmpDbContext db, IUnitOfWork uow, IAuditWriter audit, CoverageService coverage) : IImporter, IImportBatchRules
{
    public string Key => "cmp.frameworks";
    public string LabelEn => "Framework controls";
    public string LabelAr => "ضوابط الأطر";
    public string Permission => CmpPermissions.Manage;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("framework", "Framework short code", "الرمز المختصر للإطار", true, ImportFieldType.Text, "CSCF", 20),
        new ImportField("code", "Control code", "رمز الضابط", true, ImportFieldType.Text, "CSC-1-1", 40),
        new ImportField("domain", "Domain", "المجال", true, ImportFieldType.Text, "Governance", 200),
        new ImportField("domain_ar", "Domain (Arabic)", "المجال (عربي)", false, ImportFieldType.Text, "الحوكمة", 200),
        new ImportField("title_en", "Title (English)", "العنوان (إنجليزي)", false, ImportFieldType.Text, "Policy is documented", ImportRules.MaxTitle),
        new ImportField("title_ar", "Title (Arabic)", "العنوان (عربي)", false, ImportFieldType.Text, "توثيق السياسة", ImportRules.MaxTitle),
        new ImportField("text_en", "Requirement text", "نص المتطلب", false, ImportFieldType.Text, null, ImportRules.MaxText),
        new ImportField("text_ar", "Requirement text (Arabic)", "نص المتطلب (عربي)", false, ImportFieldType.Text, null, ImportRules.MaxText),
    ]);

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        if (row.Get("code") is { } code && !ImportRules.ValidCode(code))
            errors.Add(new RowError("code", "invalid_code", "Use letters, digits, dots, dashes or slashes.", "استخدم حروفًا أو أرقامًا أو نقاطًا أو شرطات."));
        if (row.Get("title_en") is null && row.Get("title_ar") is null)
            errors.Add(new RowError("title_en", "required", "Give a title in English or Arabic.", "أدخل عنوانًا بالإنجليزية أو العربية."));
        if (row.Get("title_ar") is null && row.Get("title_en") is not null)
            errors.Add(new RowError("title_ar", "missing_arabic", "No Arabic title (allowed).", "لا يوجد عنوان عربي (مسموح).", Warning: true));
        return errors;
    }

    public string NaturalKey(ImportRow row) => $"{row.Get("framework")?.ToUpperInvariant()}|{row.Get("code")?.ToUpperInvariant()}";

    private Task<Framework?> FrameworkAsync(string? shortCode, CancellationToken ct) =>
        db.Frameworks.FirstOrDefaultAsync(f => f.SupersededById == null && f.Short.ToUpper() == (shortCode ?? "").ToUpper(), ct);

    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var errors = new List<(int, RowError)>();
        foreach (var g in rows.GroupBy(r => r.Get("framework")?.ToUpperInvariant() ?? ""))
        {
            if (await FrameworkAsync(g.Key, ct) is null)
                foreach (var r in g) errors.Add((r.RowNo, new RowError("framework", "framework_not_found", "No framework has this short code.", "لا يوجد إطار بهذا الرمز.")));
        }
        return errors;
    }

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<string, RowOutcome>();
        foreach (var row in rows)
        {
            var f = await FrameworkAsync(row.Get("framework"), ct);
            var code = row.Get("code");
            var c = f is null ? null : await db.Controls.AsNoTracking().FirstOrDefaultAsync(x => x.FrameworkId == f.Id && x.Code == code, ct);
            result[NaturalKey(row)] = c is null ? RowOutcome.Create
                : c.TitleEn == row.Get("title_en") && c.TitleAr == row.Get("title_ar") && c.TextEn == row.Get("text_en") && c.TextAr == row.Get("text_ar")
                    && c.Status == ControlStatuses.Active ? RowOutcome.Unchanged : RowOutcome.Update;
        }
        return result;
    }

    public Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        int created = 0, updated = 0, unchanged = 0;
        foreach (var row in chunk)
        {
            var f = await FrameworkAsync(row.Get("framework"), c) ?? throw new EpmsProblemException(422, "import_reference_not_found");
            var domainName = row.Get("domain")!;
            var dcode = ImportRules.DomainCode(domainName);
            var dom = await db.Domains.FirstOrDefaultAsync(d => d.FrameworkId == f.Id && (d.Code == dcode || d.NameEn == domainName), c);
            if (dom is null)
            {
                var sort = await db.Domains.CountAsync(d => d.FrameworkId == f.Id, c);
                dom = new FrameworkDomain { Id = Guid.CreateVersion7(), FrameworkId = f.Id, Code = dcode, NameEn = domainName, NameAr = row.Get("domain_ar"), Sort = sort };
                db.Domains.Add(dom);
            }
            var code = row.Get("code")!;
            var ctl = await db.Controls.FirstOrDefaultAsync(x => x.FrameworkId == f.Id && x.Code == code, c);
            if (ctl is not null && ctl.TitleEn == row.Get("title_en") && ctl.TitleAr == row.Get("title_ar") && ctl.TextEn == row.Get("text_en")
                && ctl.TextAr == row.Get("text_ar") && ctl.DomainId == dom.Id && ctl.Status == ControlStatuses.Active) { unchanged++; continue; }
            if (ctl is null)
            {
                var sort = (await db.Controls.Where(x => x.FrameworkId == f.Id).Select(x => (int?)x.Sort).MaxAsync(c) ?? -1) + 1;
                ctl = new Control { Id = Guid.CreateVersion7(), FrameworkId = f.Id, Code = code, Sort = sort };
                db.Controls.Add(ctl);
                created++;
            }
            else { ctl.RowVersion++; updated++; }
            ctl.DomainId = dom.Id; ctl.TitleEn = row.Get("title_en"); ctl.TitleAr = row.Get("title_ar"); ctl.TextEn = row.Get("text_en"); ctl.TextAr = row.Get("text_ar");
            ctl.Status = ControlStatuses.Active;
            await db.SaveChangesAsync(c);
        }
        audit.Record("framework.controls_imported", "framework", "import", null, new { created, updated, unchanged });
        await coverage.RecomputeAsync(c);
        return new ImportApplyResult(created, updated, unchanged);
    }, ct);
}

/// <summary>Clause ↔ control mappings through the Import center (<c>cmp.mappings</c>): document code, control code (optionally the framework short
/// code when codes clash), optional clause number of the current version, coverage and note. Existing mappings are updated.</summary>
internal sealed class MappingImporter(CmpDbContext db, IUnitOfWork uow, IAuditWriter audit, IClock clock, IDocumentCatalogue docs, IVersionQueries versions,
    IClauseReader clauses, MappingService mappings) : IImporter, IImportBatchRules
{
    public string Key => "cmp.mappings";
    public string LabelEn => "Control mappings";
    public string LabelAr => "ربط الضوابط";
    public string Permission => CmpPermissions.Manage;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("document_code", "Document ID", "معرّف الوثيقة", true, ImportFieldType.Text, "POL-IT-0012", 40),
        new ImportField("control_code", "Control code", "رمز الضابط", true, ImportFieldType.Text, "CSC-1-4", 40),
        new ImportField("framework", "Framework short code", "الرمز المختصر للإطار", false, ImportFieldType.Text, "CSCF", 20),
        new ImportField("clause", "Clause number", "رقم البند", false, ImportFieldType.Text, "3.5", 20),
        new ImportField("coverage", "Coverage (full/partial)", "التغطية (full/partial)", true, ImportFieldType.Text, "partial", 10),
        new ImportField("note", "Note", "ملاحظة", false, ImportFieldType.Text, null, 1000),
        new ImportField("external_refs", "External references (; separated)", "مراجع خارجية (مفصولة بـ ;)", false, ImportFieldType.Text, "RISK-0142", 2000),
    ]);

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        if (row.Get("coverage") is { } c && !CoverageLevels.ValidMapping(c.ToLowerInvariant()))
            errors.Add(new RowError("coverage", "coverage_invalid", "Use full or partial.", "استخدم full أو partial."));
        try { MappingService.Refs(Split(row.Get("external_refs"))); }
        catch (ValidationFailedException) { errors.Add(new RowError("external_refs", "refs_invalid", "Use ids or https links, up to 10.", "استخدم معرّفات أو روابط https، حتى 10.")); }
        return errors;
    }

    private static string[] Split(string? s) => (s ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public string NaturalKey(ImportRow row) =>
        $"{row.Get("document_code")?.ToUpperInvariant()}|{row.Get("framework")?.ToUpperInvariant()}|{row.Get("control_code")?.ToUpperInvariant()}|{row.Get("clause")}";

    private sealed record Resolved(DocumentInfo? Doc, Control? Control, string? ClauseKey, string? ClauseNumber, bool ClauseMissing);

    private async Task<Resolved> ResolveAsync(ImportRow row, CancellationToken ct)
    {
        var doc = row.Get("document_code") is { } dc ? await docs.GetByCodeAsync(dc.ToUpperInvariant(), ct) : null;
        var code = row.Get("control_code") ?? "";
        var fw = row.Get("framework");
        var ctl = await (from x in db.Controls join f in db.Frameworks on x.FrameworkId equals f.Id
                         where f.SupersededById == null && x.Status == ControlStatuses.Active && x.Code.ToUpper() == code.ToUpper()
                             && (fw == null || f.Short.ToUpper() == fw.ToUpper())
                         orderby f.Active descending
                         select x).FirstOrDefaultAsync(ct);
        string? key = null, number = row.Get("clause");
        var missing = false;
        if (doc is not null && number is not null)
        {
            // Same rule as the mapping modal: the version on its way to publication, else the one in force.
            var v = await WorkingVersion.ResolveAsync(versions, doc.Id, ct);
            var match = v is null ? null : (await clauses.GetClausesAsync(v.Value, doc.MasterLanguage, ct)).FirstOrDefault(c => c.Number == number && !c.Heading);
            key = match?.StableKey;
            missing = match is null;
        }
        return new Resolved(doc, ctl, key, number, missing);
    }

    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var errors = new List<(int, RowError)>();
        foreach (var row in rows)
        {
            var r = await ResolveAsync(row, ct);
            if (r.Doc is null) errors.Add((row.RowNo, new RowError("document_code", "document_not_found", "No document has this ID.", "لا توجد وثيقة بهذا المعرّف.")));
            if (r.Control is null) errors.Add((row.RowNo, new RowError("control_code", "control_not_found", "No active control has this code.", "لا يوجد ضابط نشط بهذا الرمز.")));
            if (r.ClauseMissing) errors.Add((row.RowNo, new RowError("clause", "clause_not_found", "The document has no clause with this number.", "لا يوجد بند بهذا الرقم في الوثيقة.")));
        }
        return errors;
    }

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<string, RowOutcome>();
        foreach (var row in rows)
        {
            var r = await ResolveAsync(row, ct);
            var m = r.Doc is null || r.Control is null ? null
                : await db.Mappings.AsNoTracking().FirstOrDefaultAsync(x => x.ControlId == r.Control.Id && x.DocumentId == r.Doc.Id && x.ClauseStableKey == r.ClauseKey, ct);
            result[NaturalKey(row)] = m is null ? RowOutcome.Create
                : m.Coverage == row.Get("coverage")?.ToLowerInvariant() && m.Note == row.Get("note") ? RowOutcome.Unchanged : RowOutcome.Update;
        }
        return result;
    }

    public Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        int created = 0, updated = 0, unchanged = 0;
        var touched = new HashSet<Guid>();
        foreach (var row in chunk)
        {
            var r = await ResolveAsync(row, c);
            if (r.Doc is null || r.Control is null || r.ClauseMissing) throw new EpmsProblemException(422, "import_reference_not_found");
            var coverage = row.Get("coverage")!.ToLowerInvariant();
            var refs = MappingService.Refs(Split(row.Get("external_refs")));
            var m = await db.Mappings.FirstOrDefaultAsync(x => x.ControlId == r.Control.Id && x.DocumentId == r.Doc.Id && x.ClauseStableKey == r.ClauseKey, c);
            if (m is null)
            {
                m = new Mapping
                {
                    Id = Guid.CreateVersion7(), ControlId = r.Control.Id, DocumentId = r.Doc.Id, ClauseStableKey = r.ClauseKey, ClauseNumber = r.ClauseNumber,
                    Coverage = coverage, MappedBy = Guid.Empty, MappedAt = clock.UtcNow, Note = row.Get("note"), ExternalRefs = refs,
                };
                db.Mappings.Add(m);
                created++;
                audit.Record("mapping.added", "mapping", m.Id.ToString(), null, new { control = r.Control.Code, document = r.Doc.Code, clause = r.ClauseNumber, coverage, imported = true });
            }
            else if (m.Coverage == coverage && m.Note == row.Get("note") && m.ExternalRefs.SequenceEqual(refs)) { unchanged++; continue; }
            else
            {
                audit.Record("mapping.updated", "mapping", m.Id.ToString(), new { m.Coverage, m.Note }, new { coverage, note = row.Get("note"), imported = true });
                m.Coverage = coverage; m.Note = row.Get("note"); m.ExternalRefs = refs;
                updated++;
            }
            touched.Add(r.Doc.Id);
            await db.SaveChangesAsync(c);
        }
        if (touched.Count > 0) await mappings.AfterChangeAsync(touched, c);
        return new ImportApplyResult(created, updated, unchanged);
    }, ct);
}
