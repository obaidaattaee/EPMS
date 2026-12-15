using Epms.Kernel.Imports;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Authoring.Domain;
using Epms.Modules.Authoring.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Authoring.Application;

/// <summary>
/// Document templates (AUT-03, SDC-24, <c>aut.templates</c>): one row per section of a type's template. Rows are merged into the type's active
/// template (a section with the same key is replaced, new keys are added in file order, sections not in the file stay) and each type that changes
/// gets one new template version per chunk, like a save in the template editor. Existing drafts keep their structure.
/// </summary>
internal sealed class TemplateImporter(AutDbContext db, TemplateService templates, IDocumentTypeCatalogue types) : IImporter, IImportBatchRules
{
    public string Key => "aut.templates";
    public string LabelEn => "Document templates";
    public string LabelAr => "قوالب الوثائق";
    public string Permission => LibPermissions.ConfigDocuments;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("type_code", "Document type code", "رمز نوع الوثيقة", true, ImportFieldType.Text, "POL", 4),
        new ImportField("section_key", "Section key", "مفتاح القسم", true, ImportFieldType.Text, "purpose", 40),
        new ImportField("title_en", "Section title (English)", "عنوان القسم (إنجليزي)", true, ImportFieldType.Text, "Purpose", 200),
        new ImportField("title_ar", "Section title (Arabic)", "عنوان القسم (عربي)", true, ImportFieldType.Text, "الغرض", 200),
        new ImportField("guidance_en", "Guidance (English)", "الإرشاد (إنجليزي)", false, ImportFieldType.Text, "Why this policy exists.", 2000),
        new ImportField("guidance_ar", "Guidance (Arabic)", "الإرشاد (عربي)", false, ImportFieldType.Text, "سبب وجود هذه السياسة.", 2000),
        new ImportField("mandatory", "Mandatory", "إلزامي", false, ImportFieldType.Boolean, "yes", 5),
    ]);

    private static string Type(ImportRow r) => (r.Get("type_code") ?? "").ToUpperInvariant();
    private static string SectionKey(ImportRow r) => (r.Get("section_key") ?? "").ToLowerInvariant();

    public IReadOnlyList<RowError> Validate(ImportRow row) =>
        System.Text.RegularExpressions.Regex.IsMatch(SectionKey(row), "^[a-z][a-z0-9_]{1,39}$")
            ? []
            : [new RowError("section_key", "invalid_key", "Section key: lowercase letters, digits and _, 2–40 characters.", "مفتاح القسم: أحرف لاتينية صغيرة وأرقام و _، من 2 إلى 40.")];

    public string NaturalKey(ImportRow row) => $"{Type(row)}|{SectionKey(row)}";

    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var errors = new List<(int, RowError)>();
        foreach (var g in rows.GroupBy(Type))
            if (await types.GetAsync(g.Key, ct) is null)
                foreach (var r in g) errors.Add((r.RowNo, new RowError("type_code", "unknown_type", "No document type has this code.", "لا يوجد نوع وثيقة بهذا الرمز.")));
        return errors;
    }

    /// <summary>Grouped by type (in order of first appearance), file order inside a type: deterministic, and a type's rows tend to share a chunk.</summary>
    public IReadOnlyList<ImportRow> Order(IReadOnlyList<ImportRow> rows)
    {
        var first = rows.Select((r, i) => (Type(r), i)).GroupBy(x => x.Item1).ToDictionary(g => g.Key, g => g.Min(x => x.i));
        return rows.Select((r, i) => (r, i)).OrderBy(x => first[Type(x.r)]).ThenBy(x => x.i).Select(x => x.r).ToList();
    }

    private static TemplateSectionDto Section(ImportRow r) => new(SectionKey(r), r.Get("title_en")!, r.Get("title_ar")!, r.Get("guidance_en"), r.Get("guidance_ar"),
        ImportValues.Bool(r.Get("mandatory")) ?? false);

    private static bool Same(TemplateSection s, TemplateSectionDto d) =>
        s.TitleEn == d.TitleEn && s.TitleAr == d.TitleAr && s.GuidanceEn == d.GuidanceEn && s.GuidanceAr == d.GuidanceAr && s.Mandatory == d.Mandatory;

    private async Task<(Template? Active, List<TemplateSection> Sections)> ActiveAsync(string type, CancellationToken ct)
    {
        var t = await db.Templates.AsNoTracking().FirstOrDefaultAsync(x => x.TypeCode == type && x.Active, ct);
        var sections = t is null ? [] : await db.TemplateSections.AsNoTracking().Where(s => s.TemplateId == t.Id).OrderBy(s => s.Sort).ToListAsync(ct);
        return (t, sections);
    }

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<string, RowOutcome>();
        foreach (var g in rows.GroupBy(Type))
        {
            var (_, sections) = await ActiveAsync(g.Key, ct);
            foreach (var r in g)
                result[NaturalKey(r)] = sections.FirstOrDefault(s => s.Key == SectionKey(r)) is not { } s ? RowOutcome.Create
                    : Same(s, Section(r)) ? RowOutcome.Unchanged : RowOutcome.Update;
        }
        return result;
    }

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        int created = 0, updated = 0, unchanged = 0;
        foreach (var g in chunk.GroupBy(Type))
        {
            var (active, sections) = await ActiveAsync(g.Key, ct);
            var merged = sections.Select(s => new TemplateSectionDto(s.Key, s.TitleEn, s.TitleAr, s.GuidanceEn, s.GuidanceAr, s.Mandatory)).ToList();
            var changed = false;
            foreach (var r in g)
            {
                var wanted = Section(r);
                var i = merged.FindIndex(s => s.Key == wanted.Key);
                if (i < 0) { merged.Add(wanted); created++; changed = true; }
                else if (merged[i] == wanted) unchanged++;
                else { merged[i] = wanted; updated++; changed = true; }
            }
            if (!changed) continue;
            var type = (await types.GetAsync(g.Key, ct))!;
            await templates.SaveVersionAsync(g.Key, active, new SaveTemplateRequest(g.Key, active?.NameEn ?? $"{type.NameEn} template",
                active?.NameAr ?? $"قالب {type.NameAr}", merged), ct);
        }
        return new ImportApplyResult(created, updated, unchanged);
    }
}
