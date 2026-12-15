using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Epms.Kernel.Audit;
using Epms.Kernel.Events;
using Epms.Kernel.Files;
using Epms.Kernel.Imports;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Lib.Domain;
using Epms.Modules.Lib.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Lib.Application;

/// <summary>Job options of the document importer: the ZIP holding the source files (uploaded through the kernel file service).</summary>
public sealed record LibImportOptions(Guid? ZipFileId);

/// <summary>
/// Bulk import of legacy documents (LIB-08, SDC-24) on the kernel pipeline (dry run, error file, history). Errors skip the row;
/// warnings (Arabic title missing, unknown category mapped to the default) are reported and the row is imported. Rows become Draft
/// documents with new codes; the natural key makes a re-run idempotent.
/// </summary>
internal sealed class DocumentImporter(LibDbContext db, IUserDirectory users, ITaxonomy taxonomy, IDocumentTypeCatalogue types, IOrgDirectory org,
    IMetadataSchema schema, IDocumentCodeGenerator codes, IFileService files, ImportContext context, IAuditWriter audit, IOutbox outbox, IClock clock,
    IEnumerable<IAttachmentTextExtractor> extractors)
    : IImporter, IImportBatchRules
{
    public const string ImporterKey = "lib.documents";
    public string Key => ImporterKey;
    public string LabelEn => "Documents";
    public string LabelAr => "الوثائق";
    public string Permission => LibPermissions.ConfigDocuments;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("title_en", "Title (English)", "العنوان (إنجليزي)", false, ImportFieldType.Text, "Travel and Expense Policy", 300),
        new ImportField("title_ar", "Title (Arabic)", "العنوان (عربي)", false, ImportFieldType.Text, "سياسة السفر والمصروفات", 300),
        new ImportField("type", "Type code", "رمز النوع", true, ImportFieldType.Text, "POL", 10),
        new ImportField("category", "Category", "الفئة", true, ImportFieldType.Text, "finance", 60),
        new ImportField("department", "Department code", "رمز الإدارة", true, ImportFieldType.Text, "FIN", 10),
        new ImportField("owner_email", "Owner e-mail", "بريد المالك", true, ImportFieldType.Email, "sara.alqahtani@nour.example", 254),
        new ImportField("classification", "Classification", "التصنيف", false, ImportFieldType.Text, "internal", 20),
        new ImportField("effective_date", "Effective date", "تاريخ السريان", false, ImportFieldType.Date, "2025-01-01", 10),
        new ImportField("review_months", "Review every (months)", "المراجعة كل (أشهر)", false, ImportFieldType.Integer, "12", 3),
        new ImportField("file_name", "File name in ZIP", "اسم الملف في الأرشيف", false, ImportFieldType.Text, "travel-policy.docx", 260),
        new ImportField("summary_en", "Summary (English)", "الملخص (إنجليزي)", false, ImportFieldType.Text, null, 2000),
        new ImportField("summary_ar", "Summary (Arabic)", "الملخص (عربي)", false, ImportFieldType.Text, null, 2000),
        new ImportField("frameworks", "Frameworks", "الأطر", false, ImportFieldType.Text, "f1;f2", 200),
        new ImportField("tags", "Tags", "الوسوم", false, ImportFieldType.Text, "travel;expenses", 300),
        new ImportField("custom", "Custom fields (key=value; …)", "الحقول المخصصة (مفتاح=قيمة؛ …)", false, ImportFieldType.Text, "regulatory_ref=SAMA-CSF-3.3", 2000),
    ]);

    // ── Issue messages (each code is unit-tested) ──────────────────────────────────────────────────────────────

    internal static RowError Issue(string code, string? column = null, string? arg = null) => code switch
    {
        "title_missing" => new(column ?? "title_en", code, "A title in English or Arabic is required.", "العنوان بالإنجليزية أو العربية مطلوب."),
        "invalid_classification" => new(column ?? "classification", code, "Classification must be public, internal, confidential or restricted.", "يجب أن يكون التصنيف عامًا أو داخليًا أو سريًا أو مقيدًا."),
        "restricted_not_importable" => new(column ?? "classification", code, "Restricted documents need an explicit assignment; create them in the app.", "الوثائق المقيدة تحتاج إسنادًا صريحًا؛ أنشئها من التطبيق."),
        "invalid_review_months" => new(column ?? "review_months", code, "Review frequency must be 1–120 months.", "يجب أن يكون تكرار المراجعة من 1 إلى 120 شهرًا."),
        "missing_effective_date" => new(column ?? "effective_date", code, "Effective date is missing.", "تاريخ السريان غير موجود."),
        "owner_not_found" => new(column ?? "owner_email", code, $"No active user has the e-mail {arg}.", $"لا يوجد مستخدم نشط بالبريد {arg}."),
        "unknown_type" => new(column ?? "type", code, $"Document type {arg} doesn't exist or is inactive.", $"نوع الوثيقة {arg} غير موجود أو غير نشط."),
        "unknown_department" => new(column ?? "department", code, $"Department {arg} doesn't exist or is inactive.", $"الإدارة {arg} غير موجودة أو غير نشطة."),
        "file_not_in_zip" => new(column ?? "file_name", code, $"{arg} isn't in the ZIP.", $"الملف {arg} غير موجود في الأرشيف."),
        "file_rejected" => new(column ?? "file_name", code, "The ZIP was rejected by the malware scan, so its files can't be imported.", "رُفض الأرشيف في فحص البرمجيات الضارة، لذلك لا يمكن استيراد ملفاته."),
        "missing_required_field" => new(column ?? "custom", code, $"Required field {arg} is empty.", $"الحقل الإلزامي {arg} فارغ."),
        "invalid_custom_field" => new(column ?? "custom", code, $"Custom field {arg} has an invalid value.", $"قيمة الحقل المخصص {arg} غير صحيحة."),
        "arabic_title_missing" => new(column ?? "title_ar", code, "No Arabic title: the translation is marked as not started.", "لا يوجد عنوان عربي: ستُعلَّم الترجمة بأنها لم تبدأ.", Warning: true),
        "unknown_category_mapped" => new(column ?? "category", code, $"Category {arg} doesn't exist; the document goes to the default category.", $"الفئة {arg} غير موجودة؛ ستوضع الوثيقة في الفئة الافتراضية.", Warning: true),
        _ => new(column, code, code, code),
    };

    private static string Lower(string? s) => (s ?? "").Trim().ToLowerInvariant();
    private static IEnumerable<string> List(string? raw) => (raw ?? "").Split([',', ';', '؛'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    internal static JsonObject ParseCustom(string? raw)
    {
        var o = new JsonObject();
        foreach (var part in List(raw))
        {
            var i = part.IndexOf('=');
            if (i > 0) o[part[..i].Trim()] = part[(i + 1)..].Trim();
        }
        return o;
    }

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        if (row.Get("title_en") is null && row.Get("title_ar") is null) errors.Add(Issue("title_missing"));
        else if (row.Get("title_ar") is null) errors.Add(Issue("arabic_title_missing"));
        var cls = Lower(row.Get("classification") ?? Classifications.Internal);
        if (!Classifications.All.Contains(cls)) errors.Add(Issue("invalid_classification"));
        else if (cls == Classifications.Restricted) errors.Add(Issue("restricted_not_importable"));
        if (row.Get("review_months") is { } rm && (!int.TryParse(rm, CultureInfo.InvariantCulture, out var m) || m is < 1 or > 120)) errors.Add(Issue("invalid_review_months"));
        if (row.Get("effective_date") is null) errors.Add(Issue("missing_effective_date"));
        return errors;
    }

    /// <summary>Type + department + English (or Arabic) title, case-insensitive: the same legacy document imported twice is the same row.</summary>
    public string NaturalKey(ImportRow row) =>
        $"{Lower(row.Get("type"))}|{Lower(row.Get("department"))}|{Lower(row.Get("title_en") ?? row.Get("title_ar"))}";

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var keys = rows.Select(NaturalKey).ToList();
        var existing = (await db.Documents.AsNoTracking().Where(d => d.ImportKey != null && keys.Contains(d.ImportKey)).Select(d => d.ImportKey!).ToListAsync(ct)).ToHashSet();
        return rows.ToDictionary(NaturalKey, r => existing.Contains(NaturalKey(r)) ? RowOutcome.Unchanged : RowOutcome.Create);
    }

    // ── Batch rules: references to users, types, departments, categories and the ZIP ────────────────────────────

    private sealed record Lookups(Dictionary<string, Guid> Owners, Dictionary<string, DocumentTypeInfo> Types, HashSet<string> Departments,
        Dictionary<string, Guid> Categories, Guid DefaultCategory, IReadOnlyDictionary<string, IReadOnlyList<MetadataFieldInfo>> Fields,
        ZipState Zip);

    private sealed record ZipState(bool Given, bool Rejected, HashSet<string> Names);

    private Lookups? _lookups;

    private async Task<Lookups> LookupsAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        if (_lookups is not null) return _lookups;
        var owners = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var email in rows.Select(r => Lower(r.Get("owner_email"))).Where(e => e.Length > 0).Distinct())
        {
            var u = (await users.FindAsync(email, 5, ct)).FirstOrDefault(x => x.Email.Equals(email, StringComparison.OrdinalIgnoreCase) && x.Status == "active");
            if (u is not null) owners[email] = u.Id;
        }
        var typeList = (await types.ListAsync(false, ct)).Where(t => t.Active).ToDictionary(t => t.Code, StringComparer.OrdinalIgnoreCase);
        var depts = (await org.UnitsAsync(ct)).Where(u => u.Active).Select(u => u.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var cats = (await taxonomy.CategoriesAsync(ct)).Where(c => c.Active).ToList();
        var byKey = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in cats) { byKey[c.Key] = c.Id; byKey[c.NameEn] = c.Id; byKey[c.NameAr] = c.Id; }
        var def = cats.FirstOrDefault(c => c.Key == "general")?.Id ?? cats.FirstOrDefault()?.Id ?? Guid.Empty;
        var fields = new Dictionary<string, IReadOnlyList<MetadataFieldInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in typeList.Keys) fields[t] = await schema.FieldsForAsync(t, ct);
        return _lookups = new Lookups(owners, typeList, depts, byKey, def, fields, await ZipAsync(ct));
    }

    private async Task<ZipState> ZipAsync(CancellationToken ct)
    {
        var id = context.OptionsAs<LibImportOptions>()?.ZipFileId;
        if (id is null) return new ZipState(false, false, []);
        var info = await files.GetAsync(id.Value, ct);
        if (info is null || info.Status == FileStatus.Rejected) return new ZipState(true, true, []);
        if (info.Status != FileStatus.Clean) return new ZipState(true, true, []); // still scanning: treated as not yet usable
        var (stream, _, _) = await files.OpenReadAsync(id.Value, ct);
        await using (stream)
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            return new ZipState(true, false, zip.Entries.Where(e => e.Length > 0).Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase));
        }
    }

    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var l = await LookupsAsync(rows, ct);
        var errors = new List<(int, RowError)>();
        foreach (var r in rows)
        {
            if (r.Get("owner_email") is { } email && !l.Owners.ContainsKey(email)) errors.Add((r.RowNo, Issue("owner_not_found", arg: email)));
            var type = r.Get("type") ?? "";
            if (!l.Types.ContainsKey(type)) errors.Add((r.RowNo, Issue("unknown_type", arg: type)));
            if (r.Get("department") is { } dept && !l.Departments.Contains(dept)) errors.Add((r.RowNo, Issue("unknown_department", arg: dept)));
            if (r.Get("category") is { } cat && !l.Categories.ContainsKey(cat)) errors.Add((r.RowNo, Issue("unknown_category_mapped", arg: cat)));
            if (r.Get("file_name") is { } file)
            {
                if (l.Zip.Rejected) errors.Add((r.RowNo, Issue("file_rejected")));
                else if (!l.Zip.Names.Contains(file)) errors.Add((r.RowNo, Issue("file_not_in_zip", arg: file)));
            }
            if (l.Fields.TryGetValue(type, out var fields))
            {
                var custom = ParseCustom(r.Get("custom"));
                foreach (var f in fields.Where(f => f.Active))
                {
                    var v = custom[f.Key]?.ToString();
                    if (f.Required && string.IsNullOrWhiteSpace(v)) errors.Add((r.RowNo, Issue("missing_required_field", arg: f.LabelEn)));
                    else if (v is not null && f.Options.Count > 0 && !f.Options.Any(o => o.Value == v)) errors.Add((r.RowNo, Issue("invalid_custom_field", arg: f.LabelEn)));
                }
            }
        }
        return errors;
    }

    // ── Apply ───────────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        var l = await LookupsAsync(chunk, ct);
        int created = 0, unchanged = 0;
        Dictionary<string, byte[]>? zip = null;
        foreach (var r in chunk)
        {
            var key = NaturalKey(r);
            if (await db.Documents.AnyAsync(d => d.ImportKey == key, ct)) { unchanged++; continue; }
            var type = l.Types[r.Get("type")!];
            var dept = r.Get("department")!.ToUpperInvariant();
            string code;
            do code = await codes.NextAsync(type.Code, dept, ct);
            while (await db.Documents.AnyAsync(d => d.Code == code, ct));
            var now = clock.UtcNow;
            var titleEn = r.Get("title_en");
            var titleAr = r.Get("title_ar");
            var effective = r.Get("effective_date") is { } ed ? DateOnly.Parse(ed, CultureInfo.InvariantCulture) : (DateOnly?)null;
            var months = r.Get("review_months") is { } rm ? int.Parse(rm, CultureInfo.InvariantCulture) : type.ReviewMonths;
            var d = new Document
            {
                Id = Guid.CreateVersion7(), Code = code, TypeCode = type.Code, TitleEn = titleEn, TitleAr = titleAr,
                SummaryEn = r.Get("summary_en"), SummaryAr = r.Get("summary_ar"),
                CategoryId = r.Get("category") is { } c && l.Categories.TryGetValue(c, out var cid) ? cid : l.DefaultCategory,
                OwnerId = l.Owners[r.Get("owner_email")!], DepartmentCode = dept, Classification = Lower(r.Get("classification") ?? Classifications.Internal),
                MasterLanguage = titleEn is null ? "ar" : "en", Languages = titleEn is not null && titleAr is not null ? ["en", "ar"] : [titleEn is null ? "ar" : "en"],
                Status = DocumentStatuses.Draft, ReviewFrequencyMonths = months, EffectiveDate = effective,
                AttestationRequired = type.AttestationDefault, TranslationStatus = titleEn is not null && titleAr is not null ? "current" : "missing",
                Custom = ParseCustom(r.Get("custom")).ToJsonString(), Tags = List(r.Get("tags")).Select(t => t.ToLowerInvariant()).Distinct().ToList(),
                FrameworkIds = List(r.Get("frameworks")).Distinct().ToList(), ImportKey = key, CreatedAt = now, UpdatedAt = now,
            };
            db.Documents.Add(d);
            if (r.Get("file_name") is { } file)
            {
                zip ??= await ReadZipAsync(ct);
                if (zip.TryGetValue(file, out var bytes))
                {
                    var fileId = await files.StoreGeneratedAsync("lib", d.Id.ToString(), file, ContentType(file), bytes, ct);
                    db.AttachmentTexts.Add(new AttachmentText { DocumentId = d.Id, FileId = fileId, Name = file, Text = ExtractText(file, bytes, extractors.LastOrDefault()), ExtractedAt = now });
                }
            }
            await db.SaveChangesAsync(ct);
            audit.Record("lib.document.imported", "lib.document", code, after: new { code, type = type.Code, title = titleEn ?? titleAr });
            outbox.Publish(new DocumentCreated(d.Id, code, type.Code, d.OwnerId));
            created++;
        }
        return new ImportApplyResult(created, 0, unchanged);
    }

    private async Task<Dictionary<string, byte[]>> ReadZipAsync(CancellationToken ct)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        if (context.OptionsAs<LibImportOptions>()?.ZipFileId is not { } id) return result;
        var (stream, _, _) = await files.OpenReadAsync(id, ct);
        await using (stream)
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            foreach (var e in zip.Entries.Where(e => e.Length > 0))
            {
                await using var s = e.Open();
                using var ms = new MemoryStream();
                await s.CopyToAsync(ms, ct);
                result[e.Name] = ms.ToArray();
            }
        }
        return result;
    }

    internal static string ContentType(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".doc" => "application/msword",
        ".txt" or ".md" => "text/plain",
        _ => "application/octet-stream",
    };

    /// <summary>
    /// Plain-text sources are indexed directly, Word and PDF through the M04 extractor (LIB-05). Scanned PDFs without a text layer need OCR,
    /// which arrives with the Tika image in M23 (D-M03-3).
    /// </summary>
    internal static string ExtractText(string name, byte[] bytes, IAttachmentTextExtractor? extractor = null) =>
        Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".txt" or ".md" => Encoding.UTF8.GetString(bytes),
            ".docx" or ".pdf" when extractor is not null => extractor.Extract(name, bytes),
            _ => "",
        };
}
