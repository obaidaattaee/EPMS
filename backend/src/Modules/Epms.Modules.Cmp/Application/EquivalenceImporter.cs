using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Imports;
using Epms.Kernel.Time;
using Epms.Modules.Cmp.Contracts;
using Epms.Modules.Cmp.Domain;
using Epms.Modules.Cmp.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Cmp.Application;

/// <summary>
/// Cross-framework equivalences (CMP-05, SDC-24, <c>cmp.equivalences</c>): two controls of different current frameworks, each named by framework
/// short code + control code, with an optional basis. The pair is unordered (A≡B is B≡A); an existing pair has its basis updated.
/// </summary>
internal sealed class EquivalenceImporter(CmpDbContext db, IUnitOfWork uow, IAuditWriter audit, IClock clock, CoverageService coverage)
    : IImporter, IImportBatchRules
{
    public string Key => "cmp.equivalences";
    public string LabelEn => "Control equivalences";
    public string LabelAr => "تكافؤ الضوابط";
    public string Permission => CmpPermissions.Manage;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("framework_a", "Framework A short code", "الرمز المختصر للإطار أ", true, ImportFieldType.Text, "CSCF", 20),
        new ImportField("control_a", "Control A code", "رمز الضابط أ", true, ImportFieldType.Text, "CSC-1-1", 40),
        new ImportField("framework_b", "Framework B short code", "الرمز المختصر للإطار ب", true, ImportFieldType.Text, "ISO27001", 20),
        new ImportField("control_b", "Control B code", "رمز الضابط ب", true, ImportFieldType.Text, "A.5.1", 40),
        new ImportField("basis_en", "Basis (English)", "الأساس (إنجليزي)", false, ImportFieldType.Text, "Same policy requirement", 300),
        new ImportField("basis_ar", "Basis (Arabic)", "الأساس (عربي)", false, ImportFieldType.Text, "نفس متطلب السياسة", 300),
    ]);

    private static string Up(string? s) => (s ?? "").Trim().ToUpperInvariant();

    public IReadOnlyList<RowError> Validate(ImportRow row) =>
        Up(row.Get("framework_a")) == Up(row.Get("framework_b"))
            ? [new RowError("framework_b", "equivalence_same_framework", "The two controls must be in different frameworks.", "يجب أن يكون الضابطان في إطارين مختلفين.")]
            : [];

    public string NaturalKey(ImportRow row)
    {
        var a = $"{Up(row.Get("framework_a"))}:{Up(row.Get("control_a"))}";
        var b = $"{Up(row.Get("framework_b"))}:{Up(row.Get("control_b"))}";
        return string.CompareOrdinal(a, b) <= 0 ? $"{a}|{b}" : $"{b}|{a}";
    }

    private async Task<Control?> ControlAsync(string? framework, string? code, CancellationToken ct)
    {
        var fw = Up(framework);
        var c = Up(code);
        return await (from x in db.Controls join f in db.Frameworks on x.FrameworkId equals f.Id
                      where f.SupersededById == null && x.Status == ControlStatuses.Active && f.Short.ToUpper() == fw && x.Code.ToUpper() == c
                      select x).FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var errors = new List<(int, RowError)>();
        foreach (var r in rows)
            foreach (var side in new[] { "a", "b" })
                if (await ControlAsync(r.Get($"framework_{side}"), r.Get($"control_{side}"), ct) is null)
                    errors.Add((r.RowNo, new RowError($"control_{side}", "control_not_found", "No active control of a current framework has this code.",
                        "لا يوجد ضابط نشط في إطار حالي بهذا الرمز.")));
        return errors;
    }

    private Task<Equivalence?> FindAsync(Guid a, Guid b, CancellationToken ct) =>
        db.Equivalences.FirstOrDefaultAsync(e => (e.ControlA == a && e.ControlB == b) || (e.ControlA == b && e.ControlB == a), ct);

    private static string? Clean(string? s) => Texts.Clean(s, 300);

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<string, RowOutcome>();
        foreach (var r in rows)
        {
            var a = await ControlAsync(r.Get("framework_a"), r.Get("control_a"), ct);
            var b = await ControlAsync(r.Get("framework_b"), r.Get("control_b"), ct);
            var e = a is null || b is null ? null : await db.Equivalences.AsNoTracking()
                .FirstOrDefaultAsync(x => (x.ControlA == a.Id && x.ControlB == b.Id) || (x.ControlA == b.Id && x.ControlB == a.Id), ct);
            result[NaturalKey(r)] = e is null ? RowOutcome.Create
                : e.BasisEn == Clean(r.Get("basis_en")) && e.BasisAr == Clean(r.Get("basis_ar")) ? RowOutcome.Unchanged : RowOutcome.Update;
        }
        return result;
    }

    public Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        int created = 0, updated = 0, unchanged = 0;
        foreach (var r in chunk)
        {
            var a = await ControlAsync(r.Get("framework_a"), r.Get("control_a"), c);
            var b = await ControlAsync(r.Get("framework_b"), r.Get("control_b"), c);
            if (a is null || b is null) throw new Epms.Kernel.Api.EpmsProblemException(422, "import_reference_not_found");
            var e = await FindAsync(a.Id, b.Id, c);
            var en = Clean(r.Get("basis_en"));
            var ar = Clean(r.Get("basis_ar"));
            if (e is null)
            {
                e = new Equivalence { Id = Guid.CreateVersion7(), ControlA = a.Id, ControlB = b.Id, BasisEn = en, BasisAr = ar, CreatedBy = Guid.Empty, CreatedAt = clock.UtcNow };
                db.Equivalences.Add(e);
                audit.Record("equivalence.added", "equivalence", e.Id.ToString(), null, new { a = a.Code, b = b.Code, e.BasisEn, e.BasisAr, imported = true });
                created++;
            }
            else if (e.BasisEn == en && e.BasisAr == ar) { unchanged++; continue; }
            else
            {
                audit.Record("equivalence.updated", "equivalence", e.Id.ToString(), new { e.BasisEn, e.BasisAr }, new { basisEn = en, basisAr = ar, imported = true });
                e.BasisEn = en; e.BasisAr = ar;
                updated++;
            }
            await db.SaveChangesAsync(c);
        }
        if (created > 0) await coverage.RecomputeAsync(c);
        return new ImportApplyResult(created, updated, unchanged);
    }, ct);
}
