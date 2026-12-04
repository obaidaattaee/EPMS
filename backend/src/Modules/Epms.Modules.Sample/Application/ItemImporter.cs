using Epms.Kernel.Audit;
using Epms.Kernel.Imports;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Sample.Contracts;
using Epms.Modules.Sample.Domain;
using Epms.Modules.Sample.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Sample.Application;

/// <summary>Sample importer: a field schema plus apply. The kernel does everything else (SDC-24).</summary>
public sealed class ItemImporter(SampleDbContext db, IClock clock, ICurrentUser user, IAuditWriter audit) : IImporter
{
    public string Key => "sample.items";
    public string LabelEn => "Sample items";
    public string LabelAr => "عناصر تجريبية";
    public string Permission => SamplePermissions.Import;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("code", "Code", "الرمز", true, ImportFieldType.Text, "ITEM-0001", Item.CodeMax),
        new ImportField("name", "Name", "الاسم", true, ImportFieldType.Text, "First item", Item.NameMax),
        new ImportField("description", "Description", "الوصف", false, ImportFieldType.Text, "Optional notes", Item.DescriptionMax),
    ]);

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var code = row.Get("code")!;
        return code.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
            ? []
            : [new RowError("code", "invalid_code", "Code may contain only letters, digits and dashes.", "يجب أن يحتوي الرمز على حروف وأرقام وشرطات فقط.")];
    }

    public string NaturalKey(ImportRow row) => Item.NormalizeCode(row.Get("code")!);

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var keys = rows.Select(NaturalKey).ToList();
        var existing = new Dictionary<string, Item>();
        foreach (var batch in keys.Chunk(1000))
            foreach (var i in await db.Items.AsNoTracking().Where(i => batch.Contains(i.Code)).ToListAsync(ct))
                existing[i.Code] = i;
        return rows.ToDictionary(NaturalKey, r =>
            !existing.TryGetValue(NaturalKey(r), out var cur) ? RowOutcome.Create
            : cur.Name == r.Get("name") && cur.Description == r.Get("description") ? RowOutcome.Unchanged : RowOutcome.Update);
    }

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        var keys = chunk.Select(NaturalKey).ToList();
        var existing = await db.Items.Where(i => keys.Contains(i.Code)).ToDictionaryAsync(i => i.Code, ct);
        int created = 0, updated = 0, unchanged = 0;
        foreach (var row in chunk)
        {
            var key = NaturalKey(row);
            if (existing.TryGetValue(key, out var cur))
            {
                if (cur.Update(row.Get("name")!, row.Get("description"), clock.UtcNow)) updated++;
                else unchanged++;
            }
            else
            {
                db.Items.Add(Item.Create(key, row.Get("name")!, row.Get("description"), null, user.UserId, clock.UtcNow));
                created++;
            }
        }
        audit.Record("sample.item.imported", "sample.item", "bulk", after: new { created, updated, unchanged });
        return new ImportApplyResult(created, updated, unchanged);
    }
}
