using System.Globalization;
using System.Text.RegularExpressions;
using Epms.Kernel.Audit;
using Epms.Kernel.Imports;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Adm.Domain;
using Epms.Modules.Adm.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Adm.Application;

internal static partial class ImportHelp
{
    [GeneratedRegex("^[A-Z0-9]{2,10}$")] public static partial Regex UnitCode();

    public static RowError Error(string column, string code, string en, string ar) => new(column, code, en, ar);

    public static string Lower(string? s) => (s ?? "").Trim().ToLowerInvariant();

    /// <summary>Finds active users by exact e-mail, case-insensitively.</summary>
    public static async Task<Dictionary<string, Guid>> UsersByEmailAsync(IUserDirectory users, IEnumerable<string> emails, CancellationToken ct)
    {
        var result = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var email in emails.Select(Lower).Where(e => e.Length > 0).Distinct())
        {
            var match = (await users.FindAsync(email, 5, ct)).FirstOrDefault(u => u.Email.Equals(email, StringComparison.OrdinalIgnoreCase));
            if (match is not null) result[email] = match.Id;
        }
        return result;
    }

    public static IEnumerable<string> SplitList(string? raw) =>
        (raw ?? "").Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>
/// Org units importer (ADM-02, SDC-24). Upserts by code; parents may be defined anywhere in the file. Cycles and unknown parents
/// are rejected at dry run, rows are applied parents first, and the report shows the resulting tree depth.
/// </summary>
public sealed class OrgUnitImporter(AdmDbContext db, OrgHandlers org, IUserDirectory users, IAuditWriter audit) : IImporter, IImportBatchRules
{
    public string Key => "adm.org_units";
    public string LabelEn => "Org units";
    public string LabelAr => "الوحدات التنظيمية";
    public string Permission => AdmPermissions.ConfigOrg;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("code", "Code", "الرمز", true, ImportFieldType.Text, "FIN", 10),
        new ImportField("name_en", "Name (English)", "الاسم (إنجليزي)", true, ImportFieldType.Text, "Finance", 120),
        new ImportField("name_ar", "Name (Arabic)", "الاسم (عربي)", true, ImportFieldType.Text, "المالية", 120),
        new ImportField("parent_code", "Parent code", "رمز الوحدة الأم", false, ImportFieldType.Text, "CEO", 10),
        new ImportField("head_email", "Head e-mail", "بريد رئيس الوحدة", false, ImportFieldType.Email, "khalid.alotaibi@nour.example", 254),
    ]);

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        var code = row.Get("code")?.ToUpperInvariant();
        if (code is not null && !ImportHelp.UnitCode().IsMatch(code))
            errors.Add(ImportHelp.Error("code", "invalid_code", "Code must be 2–10 capital letters or digits.", "يجب أن يكون الرمز من 2 إلى 10 أحرف لاتينية كبيرة أو أرقام."));
        var parent = row.Get("parent_code")?.ToUpperInvariant();
        if (parent is not null && !ImportHelp.UnitCode().IsMatch(parent))
            errors.Add(ImportHelp.Error("parent_code", "invalid_code", "Parent code must be 2–10 capital letters or digits.", "يجب أن يكون رمز الوحدة الأم من 2 إلى 10 أحرف لاتينية كبيرة أو أرقام."));
        if (parent is not null && parent == code)
            errors.Add(ImportHelp.Error("parent_code", "cycle", "A unit can't be its own parent.", "لا يمكن أن تكون الوحدة أمًّا لنفسها."));
        return errors;
    }

    public string NaturalKey(ImportRow row) => row.Get("code")!.ToUpperInvariant();

    private static string? Parent(ImportRow r) => r.Get("parent_code")?.ToUpperInvariant();

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var all = await db.OrgUnits.AsNoTracking().ToListAsync(ct);
        var byCode = all.ToDictionary(u => u.Code);
        var heads = await ImportHelp.UsersByEmailAsync(users, rows.Select(r => r.Get("head_email") ?? ""), ct);
        var result = new Dictionary<string, RowOutcome>();
        foreach (var r in rows)
        {
            var key = NaturalKey(r);
            if (!byCode.TryGetValue(key, out var u)) { result[key] = RowOutcome.Create; continue; }
            var parentCode = u.ParentId is { } p ? all.FirstOrDefault(x => x.Id == p)?.Code : null;
            var head = r.Get("head_email") is { } e && heads.TryGetValue(e, out var h) ? h : u.HeadUserId;
            result[key] = u.Active && u.NameEn == r.Get("name_en") && u.NameAr == r.Get("name_ar") && parentCode == Parent(r) && head == u.HeadUserId
                ? RowOutcome.Unchanged : RowOutcome.Update;
        }
        return result;
    }

    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var errors = new List<(int, RowError)>();
        var all = await db.OrgUnits.AsNoTracking().ToListAsync(ct);
        // The resulting tree: the database, overridden by the file.
        var parentOf = all.ToDictionary(u => u.Code, u => u.ParentId is { } p ? all.FirstOrDefault(x => x.Id == p)?.Code : null);
        foreach (var r in rows) parentOf[NaturalKey(r)] = Parent(r);
        foreach (var r in rows.Where(r => Parent(r) is { } p && !parentOf.ContainsKey(p)))
            errors.Add((r.RowNo, ImportHelp.Error("parent_code", "unknown_parent", $"Parent {Parent(r)} isn't in the file or the org chart.",
                $"الوحدة الأم {Parent(r)} غير موجودة في الملف ولا في الهيكل.")));
        foreach (var r in rows)
        {
            var seen = new HashSet<string> { NaturalKey(r) };
            for (var cur = Parent(r); cur is not null; cur = parentOf.GetValueOrDefault(cur))
                if (!seen.Add(cur))
                {
                    errors.Add((r.RowNo, ImportHelp.Error("parent_code", "cycle", "This parent would create a loop in the org chart.",
                        "هذه الوحدة الأم تُنشئ حلقة في الهيكل التنظيمي.")));
                    break;
                }
        }
        var emails = rows.Select(r => r.Get("head_email")).Where(e => e is not null).Select(e => e!).ToList();
        var known = await ImportHelp.UsersByEmailAsync(users, emails, ct);
        foreach (var r in rows.Where(r => r.Get("head_email") is { } e && !known.ContainsKey(e)))
            errors.Add((r.RowNo, ImportHelp.Error("head_email", "unknown_user", "No active user has this e-mail.", "لا يوجد مستخدم نشط بهذا البريد.")));
        return errors;
    }

    /// <summary>Parents before children; ties keep the file order (deterministic for resumed commits).</summary>
    public IReadOnlyList<ImportRow> Order(IReadOnlyList<ImportRow> rows)
    {
        var inFile = rows.ToDictionary(NaturalKey, r => r, StringComparer.Ordinal);
        int Level(ImportRow r)
        {
            var level = 0;
            var seen = new HashSet<string>();
            for (var p = Parent(r); p is not null && inFile.TryGetValue(p, out var pr) && seen.Add(p); p = Parent(pr)) level++;
            return level;
        }
        return rows.Select((r, i) => (r, i)).OrderBy(x => Level(x.r)).ThenBy(x => x.i).Select(x => x.r).ToList();
    }

    public IReadOnlyDictionary<string, string>? Summarize(IReadOnlyList<ImportRow> rows)
    {
        var parentOf = db.OrgUnits.AsNoTracking().ToList() is var all
            ? all.ToDictionary(u => u.Code, u => u.ParentId is { } p ? all.FirstOrDefault(x => x.Id == p)?.Code : null)
            : [];
        foreach (var r in rows) parentOf[NaturalKey(r)] = Parent(r);
        return new Dictionary<string, string> { ["depth"] = OrgTree.Depth(parentOf).ToString(CultureInfo.InvariantCulture) };
    }

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        int created = 0, updated = 0, unchanged = 0;
        var heads = await ImportHelp.UsersByEmailAsync(users, chunk.Select(r => r.Get("head_email") ?? ""), ct);
        foreach (var r in chunk)
        {
            var code = NaturalKey(r);
            var existing = await db.OrgUnits.AsNoTracking().FirstOrDefaultAsync(u => u.Code == code, ct);
            Guid? parentId = Parent(r) is { } pc ? (await db.OrgUnits.AsNoTracking().FirstAsync(u => u.Code == pc, ct)).Id : null;
            var head = r.Get("head_email") is { } e && heads.TryGetValue(e, out var h) ? h : existing?.HeadUserId;
            var saved = await org.SaveUnitAsync(existing?.Id, new SaveOrgUnitRequest(code, r.Get("name_en")!, r.Get("name_ar")!, parentId, head),
                OrgSources.Import, IfMatch.Any, ct);
            var changed = existing is null || saved.Version != existing.Version;
            if (existing is { Active: false })
            {
                await org.SetUnitActiveCoreAsync(saved, await db.OrgUnits.ToListAsync(ct), true, ct);
                changed = true;
            }
            await db.SaveChangesAsync(ct);
            if (existing is null) created++; else if (changed) updated++; else unchanged++;
        }
        audit.Record("adm.org_unit.imported", "adm.org_unit", "bulk", after: new { created, updated, unchanged });
        return new ImportApplyResult(created, updated, unchanged);
    }
}

/// <summary>Locations importer. Upserts by English name.</summary>
public sealed class LocationImporter(AdmDbContext db, OrgHandlers org, IAuditWriter audit) : IImporter
{
    public string Key => "adm.locations";
    public string LabelEn => "Locations";
    public string LabelAr => "المواقع";
    public string Permission => AdmPermissions.ConfigOrg;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("name_en", "Name (English)", "الاسم (إنجليزي)", true, ImportFieldType.Text, "Riyadh HQ", 120),
        new ImportField("name_ar", "Name (Arabic)", "الاسم (عربي)", true, ImportFieldType.Text, "المقر الرئيسي — الرياض", 120),
        new ImportField("city", "City", "المدينة", false, ImportFieldType.Text, "Riyadh", 120),
        new ImportField("country", "Country", "الدولة", false, ImportFieldType.Text, "SA", 60),
        new ImportField("time_zone", "Time zone", "المنطقة الزمنية", false, ImportFieldType.Text, "Asia/Riyadh", 60),
    ]);

    public IReadOnlyList<RowError> Validate(ImportRow row) =>
        row.Get("time_zone") is { } tz && !TimeZoneInfo.TryFindSystemTimeZoneById(tz, out _)
            ? [ImportHelp.Error("time_zone", "unknown_time_zone", "Unknown time zone (use an IANA name such as Asia/Riyadh).", "منطقة زمنية غير معروفة (استخدم اسمًا مثل Asia/Riyadh).")]
            : [];

    public string NaturalKey(ImportRow row) => ImportHelp.Lower(row.Get("name_en"));

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var existing = (await db.Locations.AsNoTracking().ToListAsync(ct)).ToDictionary(l => l.NameEn.ToLowerInvariant());
        return rows.ToDictionary(NaturalKey, r => !existing.TryGetValue(NaturalKey(r), out var l) ? RowOutcome.Create
            : l.NameEn == r.Get("name_en") && l.NameAr == r.Get("name_ar") && l.City == r.Get("city") && l.Country == r.Get("country") && l.TimeZone == r.Get("time_zone")
                ? RowOutcome.Unchanged : RowOutcome.Update);
    }

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        int created = 0, updated = 0, unchanged = 0;
        foreach (var r in chunk)
        {
            var name = NaturalKey(r);
            var existing = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.NameEn.ToLower() == name, ct);
            var saved = await org.SaveLocationCoreAsync(existing?.Id, new SaveLocationRequest(r.Get("name_en")!, r.Get("name_ar")!, r.Get("city"), r.Get("country"),
                r.Get("time_zone")), OrgSources.Import, IfMatch.Any, ct);
            await db.SaveChangesAsync(ct);
            if (existing is null) created++; else if (saved.Version != existing.Version) updated++; else unchanged++;
        }
        audit.Record("adm.location.imported", "adm.location", "bulk", after: new { created, updated, unchanged });
        return new ImportApplyResult(created, updated, unchanged);
    }
}

/// <summary>Job titles importer. Upserts by English name.</summary>
public sealed class JobTitleImporter(AdmDbContext db, OrgHandlers org, IAuditWriter audit) : IImporter
{
    public string Key => "adm.job_titles";
    public string LabelEn => "Job titles";
    public string LabelAr => "المسميات الوظيفية";
    public string Permission => AdmPermissions.ConfigOrg;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("name_en", "Name (English)", "الاسم (إنجليزي)", true, ImportFieldType.Text, "Compliance Officer", 120),
        new ImportField("name_ar", "Name (Arabic)", "الاسم (عربي)", true, ImportFieldType.Text, "مسؤول الالتزام", 120),
    ]);

    public IReadOnlyList<RowError> Validate(ImportRow row) => [];

    public string NaturalKey(ImportRow row) => ImportHelp.Lower(row.Get("name_en"));

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var existing = (await db.JobTitles.AsNoTracking().ToListAsync(ct)).ToDictionary(t => t.NameEn.ToLowerInvariant());
        return rows.ToDictionary(NaturalKey, r => !existing.TryGetValue(NaturalKey(r), out var t) ? RowOutcome.Create
            : t.NameEn == r.Get("name_en") && t.NameAr == r.Get("name_ar") ? RowOutcome.Unchanged : RowOutcome.Update);
    }

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        int created = 0, updated = 0, unchanged = 0;
        foreach (var r in chunk)
        {
            var name = NaturalKey(r);
            var existing = await db.JobTitles.AsNoTracking().FirstOrDefaultAsync(t => t.NameEn.ToLower() == name, ct);
            var saved = await org.SaveJobTitleCoreAsync(existing?.Id, new SaveJobTitleRequest(r.Get("name_en")!, r.Get("name_ar")!), OrgSources.Import, IfMatch.Any, ct);
            await db.SaveChangesAsync(ct);
            if (existing is null) created++; else if (saved.Version != existing.Version) updated++; else unchanged++;
        }
        audit.Record("adm.job_title.imported", "adm.job_title", "bulk", after: new { created, updated, unchanged });
        return new ImportApplyResult(created, updated, unchanged);
    }
}

/// <summary>Static groups importer: names plus a list of member e-mails, which replaces the members when given.</summary>
public sealed class GroupImporter(AdmDbContext db, OrgHandlers org, IUserDirectory users, IAuditWriter audit) : IImporter, IImportBatchRules
{
    public string Key => "adm.groups";
    public string LabelEn => "Groups";
    public string LabelAr => "المجموعات";
    public string Permission => AdmPermissions.ConfigOrg;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("name_en", "Name (English)", "الاسم (إنجليزي)", true, ImportFieldType.Text, "Policy champions", 120),
        new ImportField("name_ar", "Name (Arabic)", "الاسم (عربي)", true, ImportFieldType.Text, "سفراء السياسات", 120),
        new ImportField("member_emails", "Member e-mails (separated by ;)", "بريد الأعضاء (مفصول بـ ;)", false, ImportFieldType.Text,
            "sara.alqahtani@nour.example; khalid.alotaibi@nour.example", 20000),
    ]);

    public IReadOnlyList<RowError> Validate(ImportRow row) => [];

    public string NaturalKey(ImportRow row) => ImportHelp.Lower(row.Get("name_en"));

    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var errors = new List<(int, RowError)>();
        var dynamicNames = (await db.Groups.AsNoTracking().Where(g => g.Kind == GroupKinds.Dynamic).Select(g => g.NameEn.ToLower()).ToListAsync(ct)).ToHashSet();
        var known = await ImportHelp.UsersByEmailAsync(users, rows.SelectMany(r => ImportHelp.SplitList(r.Get("member_emails"))), ct);
        foreach (var r in rows)
        {
            if (dynamicNames.Contains(NaturalKey(r)))
                errors.Add((r.RowNo, ImportHelp.Error("name_en", "dynamic_group_members", "This is a dynamic group: its members come from its rule.",
                    "هذه مجموعة ديناميكية: أعضاؤها يُحدَّدون بقاعدتها.")));
            var unknown = ImportHelp.SplitList(r.Get("member_emails")).Where(e => !known.ContainsKey(e)).ToList();
            if (unknown.Count > 0)
                errors.Add((r.RowNo, ImportHelp.Error("member_emails", "unknown_user", $"No active user has these e-mails: {string.Join(", ", unknown.Take(5))}",
                    $"لا يوجد مستخدم نشط بهذه العناوين: {string.Join("، ", unknown.Take(5))}")));
        }
        return errors;
    }

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var groups = (await db.Groups.AsNoTracking().ToListAsync(ct)).ToDictionary(g => g.NameEn.ToLowerInvariant());
        var members = await db.GroupMembers.AsNoTracking().ToListAsync(ct);
        var known = await ImportHelp.UsersByEmailAsync(users, rows.SelectMany(r => ImportHelp.SplitList(r.Get("member_emails"))), ct);
        return rows.ToDictionary(NaturalKey, r =>
        {
            if (!groups.TryGetValue(NaturalKey(r), out var g)) return RowOutcome.Create;
            var sameNames = g.NameEn == r.Get("name_en") && g.NameAr == r.Get("name_ar");
            var wanted = ImportHelp.SplitList(r.Get("member_emails")).Where(known.ContainsKey).Select(e => known[e]).ToHashSet();
            var sameMembers = r.Get("member_emails") is null || wanted.SetEquals(members.Where(m => m.GroupId == g.Id).Select(m => m.UserId));
            return sameNames && sameMembers ? RowOutcome.Unchanged : RowOutcome.Update;
        });
    }

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        int created = 0, updated = 0, unchanged = 0;
        var known = await ImportHelp.UsersByEmailAsync(users, chunk.SelectMany(r => ImportHelp.SplitList(r.Get("member_emails"))), ct);
        foreach (var r in chunk)
        {
            var name = NaturalKey(r);
            var existing = await db.Groups.AsNoTracking().FirstOrDefaultAsync(g => g.NameEn.ToLower() == name, ct);
            var saved = await org.SaveGroupCoreAsync(existing?.Id, new SaveGroupRequest(r.Get("name_en")!, r.Get("name_ar")!, GroupKinds.Static, null),
                OrgSources.Import, IfMatch.Any, ct);
            await db.SaveChangesAsync(ct);
            var version = saved.Version;
            if (r.Get("member_emails") is not null)
            {
                await org.SetMembersCoreAsync(saved.Id, ImportHelp.SplitList(r.Get("member_emails")).Select(e => known[e]).Distinct().ToList(), ct);
                await db.SaveChangesAsync(ct);
            }
            var changed = existing is null || saved.Version != existing.Version || saved.Version != version;
            if (existing is null) created++; else if (changed) updated++; else unchanged++;
        }
        audit.Record("adm.group.imported", "adm.group", "bulk", after: new { created, updated, unchanged });
        return new ImportApplyResult(created, updated, unchanged);
    }
}

/// <summary>Taxonomy importer: categories (by key) and tags (by value) in one file, told apart by the "kind" column.</summary>
public sealed class TaxonomyImporter(AdmDbContext db, DocSetupHandlers setup, IAuditWriter audit) : IImporter
{
    private static readonly string[] Kinds = ["category", "tag"];

    public string Key => "adm.taxonomy";
    public string LabelEn => "Categories and tags";
    public string LabelAr => "الفئات والوسوم";
    public string Permission => AdmPermissions.ConfigDocuments;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("kind", "Kind (category or tag)", "النوع (category أو tag)", true, ImportFieldType.Text, "category", 20),
        new ImportField("key", "Key or tag", "الرمز أو الوسم", true, ImportFieldType.Text, "security", 40),
        new ImportField("name_en", "Name (English)", "الاسم (إنجليزي)", false, ImportFieldType.Text, "Information security", 120),
        new ImportField("name_ar", "Name (Arabic)", "الاسم (عربي)", false, ImportFieldType.Text, "أمن المعلومات", 120),
        new ImportField("icon", "Icon", "الأيقونة", false, ImportFieldType.Text, "shield", 40),
        new ImportField("tone", "Colour tone", "درجة اللون", false, ImportFieldType.Text, "t-navy", 20),
    ]);

    private static string Kind(ImportRow r) => ImportHelp.Lower(r.Get("kind"));

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        if (!Kinds.Contains(Kind(row)))
            errors.Add(ImportHelp.Error("kind", "invalid_kind", "Kind must be category or tag.", "يجب أن يكون النوع category أو tag."));
        else if (Kind(row) == "category")
        {
            if (row.Get("name_en") is null) errors.Add(ImportHelp.Error("name_en", "required", "Name (English) is required for a category.", "الاسم (إنجليزي) مطلوب للفئة."));
            if (row.Get("name_ar") is null) errors.Add(ImportHelp.Error("name_ar", "required", "Name (Arabic) is required for a category.", "الاسم (عربي) مطلوب للفئة."));
            if (!Regex.IsMatch(row.Get("key") ?? "", "^[a-z][a-z0-9_-]{0,39}$"))
                errors.Add(ImportHelp.Error("key", "invalid_key", "Category key: lowercase letters, digits, - and _.", "رمز الفئة: أحرف لاتينية صغيرة وأرقام و - و _."));
        }
        if (Kind(row) == "category" && row.Get("tone") is { } tone && !DocSetupHandlers.Tones.Contains(tone))
            errors.Add(ImportHelp.Error("tone", "invalid_tone", "Unknown colour tone.", "درجة لون غير معروفة."));
        if (Kind(row) == "category" && row.Get("icon") is { } icon && !Regex.IsMatch(icon, "^[a-z0-9-]{1,40}$"))
            errors.Add(ImportHelp.Error("icon", "invalid_icon", "Unknown icon name.", "اسم أيقونة غير معروف."));
        if (Kind(row) == "tag" && OrgTree.TagValue(row.Get("key") ?? "").Length is 0 or > 40)
            errors.Add(ImportHelp.Error("key", "invalid_tag", "Tags are 1–40 characters.", "الوسم من 1 إلى 40 حرفًا."));
        return errors;
    }

    public string NaturalKey(ImportRow row) => Kind(row) == "tag" ? $"tag:{OrgTree.TagValue(row.Get("key")!)}" : $"category:{row.Get("key")}";

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var categories = await db.Categories.AsNoTracking().ToDictionaryAsync(c => c.Key, ct);
        var tags = (await db.Tags.AsNoTracking().Select(t => t.Value).ToListAsync(ct)).ToHashSet();
        return rows.ToDictionary(NaturalKey, r =>
        {
            if (Kind(r) == "tag") return tags.Contains(OrgTree.TagValue(r.Get("key")!)) ? RowOutcome.Unchanged : RowOutcome.Create;
            if (!categories.TryGetValue(r.Get("key")!, out var c)) return RowOutcome.Create;
            return c.NameEn == r.Get("name_en") && c.NameAr == r.Get("name_ar") && (r.Get("icon") ?? c.Icon) == c.Icon && (r.Get("tone") ?? c.Tone) == c.Tone
                ? RowOutcome.Unchanged : RowOutcome.Update;
        });
    }

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        int created = 0, updated = 0, unchanged = 0;
        foreach (var r in chunk)
        {
            if (Kind(r) == "tag")
            {
                var (_, isNew) = await setup.CreateTagCoreAsync(new CreateTagRequest(r.Get("key")!), ct);
                if (isNew) created++; else unchanged++;
            }
            else
            {
                var key = r.Get("key")!;
                var existing = await db.Categories.AsNoTracking().FirstOrDefaultAsync(c => c.Key == key, ct);
                var saved = await setup.SaveCategoryCoreAsync(existing?.Id, new SaveCategoryRequest(key, r.Get("name_en")!, r.Get("name_ar")!, r.Get("icon"), r.Get("tone")),
                    IfMatch.Any, ct);
                if (existing is null) created++; else if (saved.Version != existing.Version) updated++; else unchanged++;
            }
            await db.SaveChangesAsync(ct);
        }
        audit.Record("adm.taxonomy.imported", "adm.category", "bulk", after: new { created, updated, unchanged });
        return new ImportApplyResult(created, updated, unchanged);
    }
}
