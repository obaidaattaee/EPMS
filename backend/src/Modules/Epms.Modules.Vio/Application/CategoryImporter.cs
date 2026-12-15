using Epms.Kernel.Audit;
using Epms.Kernel.Imports;
using Epms.Modules.Vio.Contracts;
using Epms.Modules.Vio.Domain;
using Epms.Modules.Vio.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Vio.Application;

/// <summary>
/// Report categories (VIO-01 configuration, SDC-24, <c>vio.categories</c>). Upserts by English name, case-insensitive; a new category gets a key from
/// its English name like the settings page. Case data is never importable (M16-US-07): only this configuration list.
/// </summary>
internal sealed class CategoryImporter(VioDbContext db, VioScope scope, IAuditWriter audit) : IImporter
{
    public string Key => "vio.categories";
    public string LabelEn => "Report categories";
    public string LabelAr => "فئات البلاغات";
    public string Permission => VioPermissions.Configure;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("name_en", "Name (English)", "الاسم (إنجليزي)", true, ImportFieldType.Text, "Conflict of interest", 100),
        new ImportField("name_ar", "Name (Arabic)", "الاسم (عربي)", true, ImportFieldType.Text, "تضارب المصالح", 100),
        new ImportField("active", "Active", "نشطة", false, ImportFieldType.Boolean, "yes", 5),
        new ImportField("sort", "Sort order", "الترتيب", false, ImportFieldType.Integer, "10", 6),
    ]);

    public IReadOnlyList<RowError> Validate(ImportRow row) => [];

    public string NaturalKey(ImportRow row) => (row.Get("name_en") ?? "").ToLowerInvariant();

    private static bool Same(Category c, ImportRow r) =>
        c.NameEn == r.Get("name_en") && c.NameAr == r.Get("name_ar") && c.Active == (ImportValues.Bool(r.Get("active")) ?? c.Active)
        && c.Sort == (ImportValues.Int(r.Get("sort")) ?? c.Sort);

    public Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct) =>
        scope.AsSystemAsync<IReadOnlyDictionary<string, RowOutcome>>(async c =>
        {
            var existing = (await db.Categories.AsNoTracking().ToListAsync(c)).GroupBy(x => x.NameEn.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First());
            return rows.ToDictionary(NaturalKey, r => !existing.TryGetValue(NaturalKey(r), out var x) ? RowOutcome.Create
                : Same(x, r) ? RowOutcome.Unchanged : RowOutcome.Update);
        }, ct);

    public Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct) => scope.AsSystemAsync(async c =>
    {
        int created = 0, updated = 0, unchanged = 0;
        foreach (var r in chunk)
        {
            var name = NaturalKey(r);
            var row = await db.Categories.FirstOrDefaultAsync(x => x.NameEn.ToLower() == name, c);
            if (row is not null && Same(row, r)) { unchanged++; continue; }
            if (row is null)
            {
                var keys = await db.Categories.AsNoTracking().Select(x => x.Key).ToListAsync(c);
                var key = SettingsService.Slug(r.Get("name_en")!);
                var unique = key;
                for (var i = 2; keys.Contains(unique); i++) unique = $"{key}-{i}";
                row = new Category
                {
                    Id = Guid.CreateVersion7(), Key = unique, NameEn = r.Get("name_en")!, NameAr = r.Get("name_ar")!, Active = ImportValues.Bool(r.Get("active")) ?? true,
                    Sort = ImportValues.Int(r.Get("sort")) ?? (await db.Categories.AsNoTracking().MaxAsync(x => (int?)x.Sort, c) ?? 0) + 10,
                };
                db.Categories.Add(row);
                audit.Record(AuditAction.Created, "vio_category", row.Id.ToString(), after: new { row.Key, row.NameEn, row.NameAr, row.Active, imported = true });
                created++;
            }
            else
            {
                var before = new { row.NameEn, row.NameAr, row.Active, row.Sort };
                row.NameEn = r.Get("name_en")!; row.NameAr = r.Get("name_ar")!;
                row.Active = ImportValues.Bool(r.Get("active")) ?? row.Active;
                row.Sort = ImportValues.Int(r.Get("sort")) ?? row.Sort;
                audit.Record(AuditAction.Updated, "vio_category", row.Id.ToString(), before, new { row.NameEn, row.NameAr, row.Active, row.Sort, imported = true });
                updated++;
            }
            await db.SaveChangesAsync(c);
        }
        return new ImportApplyResult(created, updated, unchanged);
    }, ct);
}
