using Epms.Kernel.Api;
using Epms.Kernel.Imports;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Adm.Domain;
using Epms.Modules.Adm.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Adm.Application;

/// <summary>
/// Public holidays (ADM-06, SDC-24, <c>adm.holidays</c>). Natural key: English name + first day. A row whose key exists replaces that holiday's
/// Arabic name, last day and Hijri flag; the config history records each change like the admin page does.
/// </summary>
public sealed class HolidayImporter(AdmDbContext db, TimeRuleHandlers handlers) : IImporter
{
    public string Key => "adm.holidays";
    public string LabelEn => "Public holidays";
    public string LabelAr => "العطل الرسمية";
    public string Permission => AdmPermissions.ConfigDocuments;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("name_en", "Name (English)", "الاسم (إنجليزي)", true, ImportFieldType.Text, "Founding Day", 120),
        new ImportField("name_ar", "Name (Arabic)", "الاسم (عربي)", true, ImportFieldType.Text, "يوم التأسيس", 120),
        new ImportField("from", "First day", "اليوم الأول", true, ImportFieldType.Date, "2027-02-22"),
        new ImportField("to", "Last day", "اليوم الأخير", false, ImportFieldType.Date, "2027-02-22"),
        new ImportField("recurring_hijri", "Repeats on the Hijri date", "يتكرر بالتاريخ الهجري", false, ImportFieldType.Boolean, "no", 5),
    ]);

    private static DateOnly From(ImportRow r) => ImportValues.Date(r.Get("from"))!.Value;
    private static DateOnly To(ImportRow r) => ImportValues.Date(r.Get("to")) ?? From(r);

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        if (ImportValues.Date(row.Get("from")) is not { } from) return [];
        var to = ImportValues.Date(row.Get("to")) ?? from;
        if (to < from) return [ImportHelp.Error("to", "before_from", "The last day is before the first day.", "اليوم الأخير قبل اليوم الأول.")];
        if (to.DayNumber - from.DayNumber > 30) return [ImportHelp.Error("to", "too_long", "A holiday is at most 31 days.", "العطلة 31 يومًا على الأكثر.")];
        return [];
    }

    public string NaturalKey(ImportRow row) => $"{ImportHelp.Lower(row.Get("name_en"))}|{row.Get("from")}";

    private Task<Holiday?> FindAsync(ImportRow r, CancellationToken ct)
    {
        var name = ImportHelp.Lower(r.Get("name_en"));
        var from = From(r);
        return db.Holidays.AsNoTracking().FirstOrDefaultAsync(h => h.NameEn.ToLower() == name && h.DateFrom == from, ct);
    }

    private static bool Same(Holiday h, ImportRow r) =>
        h.NameEn == r.Get("name_en") && h.NameAr == r.Get("name_ar") && h.DateTo == To(r) && h.RecurringHijri == (ImportValues.Bool(r.Get("recurring_hijri")) ?? false);

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<string, RowOutcome>();
        foreach (var r in rows)
            result[NaturalKey(r)] = await FindAsync(r, ct) is not { } h ? RowOutcome.Create : Same(h, r) ? RowOutcome.Unchanged : RowOutcome.Update;
        return result;
    }

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        int created = 0, updated = 0, unchanged = 0;
        foreach (var r in chunk)
        {
            var existing = await FindAsync(r, ct);
            if (existing is not null && Same(existing, r)) { unchanged++; continue; }
            await handlers.AddHolidayCoreAsync(new CreateHolidayRequest(r.Get("name_en")!, r.Get("name_ar")!, From(r), To(r),
                ImportValues.Bool(r.Get("recurring_hijri")) ?? false), ct, existing?.Id);
            if (existing is null) created++; else updated++;
        }
        return new ImportApplyResult(created, updated, unchanged);
    }
}

/// <summary>
/// Document types (ADM-03, <c>adm.document_types</c>). Upserts by code; empty optional cells keep the current value (or the default for a new
/// type). Linked content/workflow templates are not set here: they are chosen on the type page once the templates exist.
/// </summary>
public sealed class DocumentTypeImporter(AdmDbContext db, DocSetupHandlers setup) : IImporter, IImportBatchRules
{
    public string Key => "adm.document_types";
    public string LabelEn => "Document types";
    public string LabelAr => "أنواع الوثائق";
    public string Permission => AdmPermissions.ConfigDocuments;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("code", "Code", "الرمز", true, ImportFieldType.Text, "SOP", 4),
        new ImportField("name_en", "Name (English)", "الاسم (إنجليزي)", true, ImportFieldType.Text, "Standard operating procedure", 120),
        new ImportField("name_ar", "Name (Arabic)", "الاسم (عربي)", true, ImportFieldType.Text, "إجراء تشغيل قياسي", 120),
        new ImportField("id_pattern", "ID pattern", "نمط المعرّف", false, ImportFieldType.Text, IdPattern.Default, 40),
        new ImportField("icon", "Icon", "الأيقونة", false, ImportFieldType.Text, "file-text", 40),
        new ImportField("parent_codes", "Parent type codes (; separated)", "رموز الأنواع الأم (مفصولة بـ ;)", false, ImportFieldType.Text, "POL", 100),
        new ImportField("review_months", "Review every (months)", "المراجعة كل (أشهر)", false, ImportFieldType.Integer, "12", 3),
        new ImportField("retention_years", "Retention (years)", "مدة الاحتفاظ (سنوات)", false, ImportFieldType.Integer, "7", 3),
        new ImportField("publish_rule", "Publish rule", "قاعدة النشر", false, ImportFieldType.Text, PublishRules.MasterOnlyWithBanner, 40),
        new ImportField("prior_versions_visible", "Readers see prior versions", "يرى القراء الإصدارات السابقة", false, ImportFieldType.Boolean, "no", 5),
        new ImportField("attestation_default", "Attestation by default", "الإقرار افتراضيًا", false, ImportFieldType.Boolean, "yes", 5),
        new ImportField("metadata_fields", "Custom field keys (; separated)", "مفاتيح الحقول المخصصة (مفصولة بـ ;)", false, ImportFieldType.Text, "regulatory_ref", 1000),
    ]);

    private static string Code(ImportRow r) => (r.Get("code") ?? "").ToUpperInvariant();

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        if (!System.Text.RegularExpressions.Regex.IsMatch(Code(row), "^[A-Z]{2,4}$"))
            errors.Add(ImportHelp.Error("code", "invalid_code", "Code must be 2–4 capital letters.", "يجب أن يكون الرمز من 2 إلى 4 أحرف لاتينية كبيرة."));
        if (row.Get("id_pattern") is { } p && IdPattern.Validate(p) is { } perr)
            errors.Add(ImportHelp.Error("id_pattern", perr, "The ID pattern needs exactly one number token such as {####}, and only {TYPE}, {DEPT}, {YYYY}.",
                "يحتاج نمط المعرّف رمز رقم واحدًا مثل {####}، ولا يقبل إلا {TYPE} و{DEPT} و{YYYY}."));
        if (ImportValues.Int(row.Get("review_months")) is { } m && m is < 1 or > 60)
            errors.Add(ImportHelp.Error("review_months", "out_of_range", "Review frequency is 1–60 months.", "تكرار المراجعة من 1 إلى 60 شهرًا."));
        if (ImportValues.Int(row.Get("retention_years")) is { } y && y is < 0 or > 100)
            errors.Add(ImportHelp.Error("retention_years", "out_of_range", "Retention is 0–100 years.", "مدة الاحتفاظ من 0 إلى 100 سنة."));
        if (row.Get("publish_rule") is { } rule && rule is not (PublishRules.AllTranslationsCurrent or PublishRules.MasterOnlyWithBanner))
            errors.Add(ImportHelp.Error("publish_rule", "invalid_publish_rule", "Use all_translations_current or master_only_with_banner.",
                "استخدم all_translations_current أو master_only_with_banner."));
        if (row.Get("icon") is { } icon && !System.Text.RegularExpressions.Regex.IsMatch(icon, "^[a-z0-9-]{1,40}$"))
            errors.Add(ImportHelp.Error("icon", "invalid_icon", "Unknown icon name.", "اسم أيقونة غير معروف."));
        return errors;
    }

    public string NaturalKey(ImportRow row) => Code(row);

    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var errors = new List<(int, RowError)>();
        var codes = (await db.DocumentTypes.AsNoTracking().Select(t => t.Code).ToListAsync(ct)).Concat(rows.Select(Code)).ToHashSet();
        var fields = (await db.MetadataFields.AsNoTracking().Where(f => f.Active).Select(f => f.Key).ToListAsync(ct)).ToHashSet();
        foreach (var r in rows)
        {
            var parents = ImportValues.List(r.Get("parent_codes")).Select(p => p.ToUpperInvariant()).ToList();
            if (parents.Any(p => p == Code(r) || !codes.Contains(p)))
                errors.Add((r.RowNo, ImportHelp.Error("parent_codes", "unknown_parent", "A parent type isn't in the file or the system.", "نوع أم غير موجود في الملف ولا في النظام.")));
            var unknown = ImportValues.List(r.Get("metadata_fields")).Where(k => !fields.Contains(k)).ToList();
            if (unknown.Count > 0)
                errors.Add((r.RowNo, ImportHelp.Error("metadata_fields", "unknown_field", $"Unknown custom fields: {string.Join(", ", unknown.Take(5))}",
                    $"حقول مخصصة غير معروفة: {string.Join("، ", unknown.Take(5))}")));
        }
        return errors;
    }

    /// <summary>Types without parents in the file first, so a parent defined further down exists when its child is saved.</summary>
    public IReadOnlyList<ImportRow> Order(IReadOnlyList<ImportRow> rows)
    {
        var inFile = rows.Select(Code).ToHashSet();
        return rows.Select((r, i) => (r, i))
            .OrderBy(x => ImportValues.List(x.r.Get("parent_codes")).Any(p => inFile.Contains(p.ToUpperInvariant())) ? 1 : 0).ThenBy(x => x.i)
            .Select(x => x.r).ToList();
    }

    private static SaveDocumentTypeRequest Request(ImportRow r, DocumentTypeDto? e) => new(
        Code(r), r.Get("name_en")!, r.Get("name_ar")!, r.Get("icon") ?? e?.Icon, r.Get("id_pattern") ?? e?.IdPattern ?? IdPattern.Default,
        r.Get("parent_codes") is { } p ? ImportValues.List(p).Select(x => x.ToUpperInvariant()).Distinct().ToList() : e?.ParentTypeCodes ?? [],
        e?.ContentTemplateId, e?.WorkflowTemplateId, e?.WorkflowTemplateMinorId,
        ImportValues.Int(r.Get("review_months")) ?? e?.ReviewMonths ?? 12, ImportValues.Int(r.Get("retention_years")) ?? e?.RetentionYears ?? 7,
        r.Get("publish_rule") ?? e?.PublishRule ?? PublishRules.MasterOnlyWithBanner,
        ImportValues.Bool(r.Get("prior_versions_visible")) ?? e?.PriorVersionsVisible ?? false, e?.HrDisciplinaryLink ?? false,
        ImportValues.Bool(r.Get("attestation_default")) ?? e?.AttestationDefault ?? true,
        r.Get("metadata_fields") is { } f ? ImportValues.List(f).Distinct().ToList() : null);

    private static bool Same(DocumentTypeDto e, SaveDocumentTypeRequest q) =>
        e.NameEn == q.NameEn && e.NameAr == q.NameAr && e.Icon == (q.Icon ?? e.Icon) && e.IdPattern == q.IdPattern && e.ParentTypeCodes.SequenceEqual(q.ParentTypeCodes ?? [])
        && e.ReviewMonths == q.ReviewMonths && e.RetentionYears == q.RetentionYears && e.PublishRule == q.PublishRule && e.PriorVersionsVisible == q.PriorVersionsVisible
        && e.AttestationDefault == q.AttestationDefault && e.Active
        && (q.MetadataFieldKeys is null || e.MetadataFieldKeys.Order().SequenceEqual(q.MetadataFieldKeys.Order()));

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var existing = (await setup.TypesAsync(true, ct)).ToDictionary(t => t.Code);
        return rows.ToDictionary(NaturalKey, r => !existing.TryGetValue(Code(r), out var e) ? RowOutcome.Create
            : Same(e, Request(r, e)) ? RowOutcome.Unchanged : RowOutcome.Update);
    }

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        int created = 0, updated = 0, unchanged = 0;
        foreach (var r in chunk)
        {
            var e = (await setup.TypesAsync(true, ct)).FirstOrDefault(t => t.Code == Code(r));
            var req = Request(r, e);
            if (e is not null && Same(e, req)) { unchanged++; continue; }
            await setup.SaveTypeCoreAsync(e?.Code, req, IfMatch.Any, ct);
            if (e is { Active: false }) await setup.SetTypeActiveCoreAsync(e.Code, true, IfMatch.Any, ct);
            if (e is null) created++; else updated++;
        }
        return new ImportApplyResult(created, updated, unchanged);
    }
}

/// <summary>
/// Custom metadata fields (ADM-04, <c>adm.metadata_fields</c>). Upserts by key. Options of select fields are "value|English|Arabic" items separated
/// by ";". "Applies to" lists type codes; empty means every type. A field's type can't change once documents use it (row error at commit, as in the UI).
/// </summary>
public sealed class MetadataFieldImporter(AdmDbContext db, DocSetupHandlers setup) : IImporter, IImportBatchRules
{
    public string Key => "adm.metadata_fields";
    public string LabelEn => "Custom metadata fields";
    public string LabelAr => "حقول البيانات الوصفية المخصصة";
    public string Permission => AdmPermissions.ConfigDocuments;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("key", "Key", "المفتاح", true, ImportFieldType.Text, "regulatory_ref", 63),
        new ImportField("label_en", "Label (English)", "التسمية (إنجليزي)", true, ImportFieldType.Text, "Regulatory reference", 120),
        new ImportField("label_ar", "Label (Arabic)", "التسمية (عربي)", true, ImportFieldType.Text, "المرجع التنظيمي", 120),
        new ImportField("type", "Type", "النوع", true, ImportFieldType.Text, MetadataFieldTypes.Text, 20),
        new ImportField("options", "Options (value|English|Arabic; …)", "الخيارات (القيمة|إنجليزي|عربي؛ …)", false, ImportFieldType.Text, "low|Low|منخفض; high|High|مرتفع", 4000),
        new ImportField("required", "Required", "إلزامي", false, ImportFieldType.Boolean, "no", 5),
        new ImportField("applies_to", "Applies to type codes (; separated)", "ينطبق على رموز الأنواع (مفصولة بـ ;)", false, ImportFieldType.Text, "POL;STD", 200),
        new ImportField("help_en", "Help (English)", "المساعدة (إنجليزي)", false, ImportFieldType.Text, null, 500),
        new ImportField("help_ar", "Help (Arabic)", "المساعدة (عربي)", false, ImportFieldType.Text, null, 500),
    ]);

    private static string FieldKey(ImportRow r) => (r.Get("key") ?? "").ToLowerInvariant();

    internal static List<MetadataOption>? Options(string? raw)
    {
        var list = new List<MetadataOption>();
        foreach (var item in (raw ?? "").Split([';', '؛'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = item.Split('|', StringSplitOptions.TrimEntries);
            if (parts.Length != 3 || parts.Any(p => p.Length == 0)) return null;
            list.Add(new MetadataOption(parts[0], parts[1], parts[2]));
        }
        return list;
    }

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        if (!System.Text.RegularExpressions.Regex.IsMatch(FieldKey(row), "^[a-z][a-z0-9_]{1,62}$"))
            errors.Add(ImportHelp.Error("key", "invalid_key", "Key: lowercase letters, digits and _ (snake_case).", "المفتاح: أحرف لاتينية صغيرة وأرقام و _."));
        var type = row.Get("type") ?? "";
        if (!MetadataFieldTypes.All.Contains(type))
            errors.Add(ImportHelp.Error("type", "invalid_type", $"Type must be one of: {string.Join(", ", MetadataFieldTypes.All)}.",
                $"يجب أن يكون النوع أحد: {string.Join("، ", MetadataFieldTypes.All)}."));
        var options = Options(row.Get("options"));
        if (options is null)
            errors.Add(ImportHelp.Error("options", "invalid_options", "Write options as value|English|Arabic separated by ;.", "اكتب الخيارات بصيغة القيمة|إنجليزي|عربي مفصولة بـ ;."));
        else if (type is MetadataFieldTypes.SingleSelect or MetadataFieldTypes.MultiSelect)
        {
            if (options.Count == 0) errors.Add(ImportHelp.Error("options", "required", "A select field needs options.", "حقل الاختيار يحتاج خيارات."));
            else if (options.Select(o => o.Value).Distinct().Count() != options.Count)
                errors.Add(ImportHelp.Error("options", "duplicate_option", "Option values must be unique.", "يجب ألا تتكرر قيم الخيارات."));
        }
        return errors;
    }

    public string NaturalKey(ImportRow row) => FieldKey(row);

    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var errors = new List<(int, RowError)>();
        var types = (await db.DocumentTypes.AsNoTracking().Select(t => t.Code).ToListAsync(ct)).ToHashSet();
        var all = await db.MetadataFields.AsNoTracking().ToListAsync(ct);
        foreach (var r in rows)
        {
            if (ImportValues.List(r.Get("applies_to")).Any(c => !types.Contains(c.ToUpperInvariant())))
                errors.Add((r.RowNo, ImportHelp.Error("applies_to", "unknown_type", "A document type code doesn't exist.", "رمز نوع وثيقة غير موجود.")));
            var label = ImportHelp.Lower(r.Get("label_en"));
            if (all.Any(f => f.LabelEn.ToLowerInvariant() == label && f.Key != FieldKey(r))
                || rows.Any(o => o != r && ImportHelp.Lower(o.Get("label_en")) == label && FieldKey(o) != FieldKey(r)))
                errors.Add((r.RowNo, ImportHelp.Error("label_en", "name_taken", "Another field has this label.", "يوجد حقل آخر بهذه التسمية.")));
        }
        return errors;
    }

    private static SaveMetadataFieldRequest Request(ImportRow r, MetadataFieldDto? e) => new(
        FieldKey(r), r.Get("label_en")!, r.Get("label_ar")!, r.Get("help_en") ?? e?.HelpEn, r.Get("help_ar") ?? e?.HelpAr, r.Get("type")!,
        Options(r.Get("options")) ?? [], ImportValues.Bool(r.Get("required")) ?? e?.Required ?? false,
        r.Get("applies_to") is { } a ? ImportValues.List(a).Select(x => x.ToUpperInvariant()).Distinct().ToList() : e?.AppliesToTypeCodes ?? []);

    private static bool Same(MetadataFieldDto e, SaveMetadataFieldRequest q) =>
        e.LabelEn == q.LabelEn && e.LabelAr == q.LabelAr && e.HelpEn == q.HelpEn && e.HelpAr == q.HelpAr && e.Type == q.Type && e.Required == q.Required
        && e.Active && e.AppliesToTypeCodes.Order().SequenceEqual((q.AppliesToTypeCodes ?? []).Order())
        && (q.Type is not (MetadataFieldTypes.SingleSelect or MetadataFieldTypes.MultiSelect) || e.Options.SequenceEqual(q.Options ?? []));

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var existing = (await setup.FieldsAsync(true, ct)).ToDictionary(f => f.Key);
        return rows.ToDictionary(NaturalKey, r => !existing.TryGetValue(FieldKey(r), out var e) ? RowOutcome.Create
            : Same(e, Request(r, e)) ? RowOutcome.Unchanged : RowOutcome.Update);
    }

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        int created = 0, updated = 0, unchanged = 0;
        foreach (var r in chunk)
        {
            var e = (await setup.FieldsAsync(true, ct)).FirstOrDefault(f => f.Key == FieldKey(r));
            var req = Request(r, e);
            if (e is not null && Same(e, req)) { unchanged++; continue; }
            var saved = await setup.SaveFieldCoreAsync(e?.Id, req, IfMatch.Any, ct);
            if (e is { Active: false }) await setup.SetFieldActiveCoreAsync(saved.Id, true, IfMatch.Any, ct);
            if (e is null) created++; else updated++;
        }
        return new ImportApplyResult(created, updated, unchanged);
    }
}
