using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Imports;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Rev.Contracts;
using Epms.Modules.Rev.Domain;
using Epms.Modules.Rev.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Rev.Application;

/// <summary>
/// Review schedules (REV-01, SDC-24, <c>rev.schedules</c>) carried over from a previous register: per document, the review frequency and the date it
/// was last reviewed (the anchor; next review = anchor + frequency). Only documents with a schedule, that is, published ones; a frequency that
/// differs from the type default is an override and needs a reason, like on the review page.
/// </summary>
internal sealed class ScheduleImporter(RevDbContext db, IDocumentCatalogue docs, IDocumentTypeCatalogue types, ScheduleService schedules, IAuditWriter audit,
    IUnitOfWork uow) : IImporter, IImportBatchRules
{
    public string Key => "rev.schedules";
    public string LabelEn => "Review schedules";
    public string LabelAr => "جداول المراجعة";
    public string Permission => RevPermissions.Configure;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("document_code", "Document ID", "معرّف الوثيقة", true, ImportFieldType.Text, "POL-IT-0012", 40),
        new ImportField("frequency_months", "Review every (months)", "المراجعة كل (أشهر)", false, ImportFieldType.Integer, "12", 3),
        new ImportField("last_reviewed", "Last reviewed on", "آخر مراجعة في", false, ImportFieldType.Date, "2026-03-01"),
        new ImportField("reason", "Reason for a non-default frequency", "سبب التكرار غير الافتراضي", false, ImportFieldType.Text, "Regulator asks for 6 months", ReviewDefaults.NotesMax),
    ]);

    private static string Code(ImportRow r) => (r.Get("document_code") ?? "").ToUpperInvariant();

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        if (row.Get("frequency_months") is null && row.Get("last_reviewed") is null)
            errors.Add(new RowError("frequency_months", "nothing_to_change", "Give a frequency, a last review date or both.", "أدخل التكرار أو تاريخ آخر مراجعة أو كليهما."));
        if (ImportValues.Int(row.Get("frequency_months")) is { } m && m is < 1 or > ReviewDefaults.MaxFrequencyMonths)
            errors.Add(new RowError("frequency_months", "review_frequency_invalid", $"Frequency is 1–{ReviewDefaults.MaxFrequencyMonths} months.",
                $"التكرار من 1 إلى {ReviewDefaults.MaxFrequencyMonths} شهرًا."));
        return errors;
    }

    public string NaturalKey(ImportRow row) => Code(row);

    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var errors = new List<(int, RowError)>();
        foreach (var r in rows)
        {
            var d = await docs.GetByCodeAsync(Code(r), ct);
            if (d is null) { errors.Add((r.RowNo, new RowError("document_code", "document_not_found", "No document has this ID.", "لا توجد وثيقة بهذا المعرّف."))); continue; }
            if (!await db.Schedules.AsNoTracking().AnyAsync(s => s.DocumentId == d.Id, ct))
                errors.Add((r.RowNo, new RowError("document_code", "review_not_scheduled", "The document isn't published, so it has no review schedule yet.",
                    "الوثيقة غير منشورة، فليس لها جدول مراجعة بعد.")));
            var type = await types.GetAsync(d.TypeCode, ct);
            if (ImportValues.Int(r.Get("frequency_months")) is { } m && m != type?.ReviewMonths && r.Get("reason") is null)
                errors.Add((r.RowNo, new RowError("reason", "review_reason_required", "A frequency other than the type default needs a reason.",
                    "التكرار المختلف عن الافتراضي للنوع يحتاج سببًا.")));
        }
        return errors;
    }

    private static bool Same(ReviewSchedule s, ImportRow r) =>
        (ImportValues.Int(r.Get("frequency_months")) is not { } m || (s.FrequencyMonths == m && (s.FrequencySource == FrequencySources.TypeDefault || s.OverrideReason == r.Get("reason"))))
        && (ImportValues.Date(r.Get("last_reviewed")) is not { } a || s.AnchorDate == a);

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<string, RowOutcome>();
        foreach (var r in rows)
        {
            var d = await docs.GetByCodeAsync(Code(r), ct);
            var s = d is null ? null : await db.Schedules.AsNoTracking().FirstOrDefaultAsync(x => x.DocumentId == d.Id, ct);
            result[NaturalKey(r)] = s is not null && Same(s, r) ? RowOutcome.Unchanged : RowOutcome.Update;
        }
        return result;
    }

    public Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        int updated = 0, unchanged = 0;
        foreach (var r in chunk)
        {
            var d = await docs.GetByCodeAsync(Code(r), c) ?? throw new Epms.Kernel.Api.EpmsProblemException(422, "import_reference_not_found");
            var s = await db.Schedules.FirstOrDefaultAsync(x => x.DocumentId == d.Id, c) ?? throw new Epms.Kernel.Api.EpmsProblemException(409, "review_not_scheduled");
            if (Same(s, r)) { unchanged++; continue; }
            var before = new { frequency = s.FrequencyMonths, source = s.FrequencySource, anchor = s.AnchorDate, next = s.NextReviewDate };
            if (ImportValues.Date(r.Get("last_reviewed")) is { } anchor) s = await schedules.AnchorAsync(d.Id, anchor, c) ?? s;
            if (ImportValues.Int(r.Get("frequency_months")) is { } months)
            {
                var type = await types.GetAsync(d.TypeCode, c);
                var source = type is not null && months == type.ReviewMonths ? FrequencySources.TypeDefault : FrequencySources.Override;
                await schedules.SetFrequencyAsync(s, months, source, source == FrequencySources.Override ? r.Get("reason") : null, c);
            }
            // The open cycle was for the old date: close it so the sweep opens one for the new date (as on the review page).
            if (await db.Cycles.FirstOrDefaultAsync(x => x.DocumentId == d.Id && x.Status == CycleStatuses.Open, c) is { PendingOutcome: null } open
                && open.DueDate != s.NextReviewDate)
            {
                open.Status = CycleStatuses.Cancelled; open.CompletedAt = null; open.Version++;
            }
            await db.SaveChangesAsync(c);
            audit.Record("review.schedule_changed", "lib.document", d.Code, before,
                new { frequency = s.FrequencyMonths, source = s.FrequencySource, anchor = s.AnchorDate, next = s.NextReviewDate, imported = true });
            updated++;
        }
        return new ImportApplyResult(0, updated, unchanged);
    }, ct);
}

/// <summary>
/// Legal holds (REV-05, SDC-24, <c>rev.legal_holds</c>): active holds from a matter register. Natural key: name + scope; an existing active hold is
/// kept (its reason and matter are updated). Releasing a hold is never done by an import: it needs its own reason on the holds page.
/// </summary>
internal sealed class LegalHoldImporter(RevDbContext db, IDocumentCatalogue docs, IDocumentTypeCatalogue types, IOrgDirectory org, IAuditWriter audit, IClock clock,
    IUnitOfWork uow) : IImporter, IImportBatchRules
{
    private const int MinReasonLength = 10;

    public string Key => "rev.legal_holds";
    public string LabelEn => "Legal holds";
    public string LabelAr => "التجميد القانوني";
    public string Permission => RevPermissions.LegalHold;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("name_en", "Name (English)", "الاسم (إنجليزي)", true, ImportFieldType.Text, "Vendor dispute 2026", 200),
        new ImportField("name_ar", "Name (Arabic)", "الاسم (عربي)", false, ImportFieldType.Text, "نزاع المورد 2026", 200),
        new ImportField("matter_ref", "Matter reference", "مرجع القضية", false, ImportFieldType.Text, "LEG-2026-014", 100),
        new ImportField("scope_type", "Scope (document, document_type, org_unit, tenant)", "النطاق (document أو document_type أو org_unit أو tenant)", true,
            ImportFieldType.Text, HoldScopes.Document, 20),
        new ImportField("scope_ref", "Scope code", "رمز النطاق", false, ImportFieldType.Text, "POL-IT-0012", 40),
        new ImportField("reason", "Reason", "السبب", true, ImportFieldType.Text, "Preserve for litigation with vendor X", ReviewDefaults.NotesMax),
    ]);

    private static string Scope(ImportRow r) => (r.Get("scope_type") ?? "").ToLowerInvariant();
    private static string? Ref(ImportRow r) => Scope(r) == HoldScopes.Tenant ? null : r.Get("scope_ref")?.ToUpperInvariant();

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        if ((row.Get("name_en") ?? "").Length < 3)
            errors.Add(new RowError("name_en", "hold_name_invalid", "The name is 3–200 characters.", "الاسم من 3 إلى 200 حرف."));
        if (!HoldScopes.All.Contains(Scope(row)))
            errors.Add(new RowError("scope_type", "hold_scope_invalid", "Use document, document_type, org_unit or tenant.", "استخدم document أو document_type أو org_unit أو tenant."));
        else if (Scope(row) != HoldScopes.Tenant && row.Get("scope_ref") is null)
            errors.Add(new RowError("scope_ref", "required", "Give the code of the document, type or unit.", "أدخل رمز الوثيقة أو النوع أو الوحدة."));
        if ((row.Get("reason") ?? "").Length < MinReasonLength)
            errors.Add(new RowError("reason", "hold_reason_required", $"The reason is at least {MinReasonLength} characters.", $"السبب {MinReasonLength} أحرف على الأقل."));
        return errors;
    }

    public string NaturalKey(ImportRow row) => $"{row.Get("name_en")?.ToLowerInvariant()}|{Scope(row)}|{Ref(row)}";

    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var errors = new List<(int, RowError)>();
        foreach (var r in rows.Where(r => Ref(r) is not null))
        {
            var known = Scope(r) switch
            {
                HoldScopes.Document => await docs.GetByCodeAsync(Ref(r)!, ct) is not null,
                HoldScopes.DocumentType => await types.GetAsync(Ref(r)!, ct) is not null,
                _ => await org.GetUnitAsync(Ref(r)!, ct) is not null,
            };
            if (!known) errors.Add((r.RowNo, new RowError("scope_ref", "hold_scope_ref_invalid", "Nothing has this code in the chosen scope.", "لا يوجد عنصر بهذا الرمز في النطاق المختار.")));
        }
        return errors;
    }

    private Task<LegalHold?> FindAsync(ImportRow r, bool track, CancellationToken ct)
    {
        var (name, scope, sref) = (r.Get("name_en")!.ToLower(), Scope(r), Ref(r));
        var q = track ? db.Holds : db.Holds.AsNoTracking();
        return q.FirstOrDefaultAsync(h => h.ReleasedAt == null && h.NameEn.ToLower() == name && h.ScopeType == scope && h.ScopeRef == sref, ct);
    }

    private static bool Same(LegalHold h, ImportRow r) => h.NameAr == r.Get("name_ar") && h.MatterRef == r.Get("matter_ref") && h.Reason == r.Get("reason");

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<string, RowOutcome>();
        foreach (var r in rows)
            result[NaturalKey(r)] = await FindAsync(r, false, ct) is not { } h ? RowOutcome.Create : Same(h, r) ? RowOutcome.Unchanged : RowOutcome.Update;
        return result;
    }

    public Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        int created = 0, updated = 0, unchanged = 0;
        foreach (var r in chunk)
        {
            var h = await FindAsync(r, true, c);
            if (h is not null && Same(h, r)) { unchanged++; continue; }
            var isNew = h is null;
            if (h is null)
            {
                h = new LegalHold { Id = Guid.CreateVersion7(), NameEn = r.Get("name_en")!, ScopeType = Scope(r), ScopeRef = Ref(r), PlacedBy = Guid.Empty, PlacedAt = clock.UtcNow };
                db.Holds.Add(h);
                created++;
            }
            else updated++;
            h.NameAr = r.Get("name_ar"); h.MatterRef = r.Get("matter_ref"); h.Reason = r.Get("reason")!;
            await db.SaveChangesAsync(c);
            audit.Record(isNew ? "legal_hold.placed" : "legal_hold.updated", "rev.legal_hold", h.Id.ToString(),
                after: new { h.NameEn, h.ScopeType, h.ScopeRef, h.Reason, h.MatterRef, imported = true });
        }
        return new ImportApplyResult(created, updated, unchanged);
    }, ct);
}
