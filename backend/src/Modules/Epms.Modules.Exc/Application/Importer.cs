using System.Globalization;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Imports;
using Epms.Kernel.Time;
using Epms.Modules.Exc.Contracts;
using Epms.Modules.Exc.Domain;
using Epms.Modules.Exc.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Exc.Application;

/// <summary>
/// Legacy exception registers (SDC-24, <c>exc.exceptions</c>): decided exceptions only (Approved, Expired, Closed), no workflow is started; the
/// approver names are kept as text evidence. Rows that point at unknown documents or people are row errors in the dry run.
/// </summary>
internal sealed class ExceptionImporter(ExcDbContext db, IUserDirectory users, IDocumentCatalogue docs, IVersionQueries versions, IClauseReader clauses,
    IClock clock, IAuditWriter audit, Epms.Kernel.Data.IUnitOfWork uow) : IImporter, IImportBatchRules
{
    private static readonly string[] Statuses = [ExceptionStatuses.Approved, ExceptionStatuses.Expired, ExceptionStatuses.Closed];

    public string Key => "exc.exceptions";
    public string LabelEn => "Exceptions register";
    public string LabelAr => "سجل الاستثناءات";
    public string Permission => ExcPermissions.Manage;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("document_code", "Document ID", "معرّف الوثيقة", true, ImportFieldType.Text, "POL-IT-0012", 40),
        new ImportField("clauses", "Clause numbers (; separated)", "أرقام البنود (مفصولة بـ ;)", true, ImportFieldType.Text, "3.4;3.5", 200),
        new ImportField("requester_email", "Requester e-mail", "بريد مقدّم الطلب", true, ImportFieldType.Email, "rana.alharbi@nour.example", 254),
        new ImportField("title_en", "Title (English)", "العنوان (إنجليزي)", false, ImportFieldType.Text, "Design team plugins", 200),
        new ImportField("title_ar", "Title (Arabic)", "العنوان (عربي)", false, ImportFieldType.Text, "إضافات فريق التصميم", 200),
        new ImportField("justification", "Business justification", "المبرر", true, ImportFieldType.Text, "Needed for campaign work", 4000),
        new ImportField("likelihood", "Likelihood (1-5)", "الاحتمالية (1-5)", true, ImportFieldType.Integer, "2", 1),
        new ImportField("impact", "Impact (1-5)", "الأثر (1-5)", true, ImportFieldType.Integer, "2", 1),
        new ImportField("start_date", "Start date", "تاريخ البدء", true, ImportFieldType.Date, "2026-03-01"),
        new ImportField("expiry_date", "Expiry date", "تاريخ الانتهاء", true, ImportFieldType.Date, "2027-02-28"),
        new ImportField("status", "Status (approved/expired/closed)", "الحالة (approved/expired/closed)", true, ImportFieldType.Text, "approved", 10),
        new ImportField("controls", "Compensating controls (; separated)", "الضوابط التعويضية (مفصولة بـ ;)", false, ImportFieldType.Text, "Allow-list; quarterly review", 2000),
        new ImportField("approvers", "Approved by (names)", "اعتمده (الأسماء)", false, ImportFieldType.Text, "Omar Al-Harbi; Yousef Al-Qahtani", 500),
    ]);

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        if (string.IsNullOrWhiteSpace(row.Get("title_en")) && string.IsNullOrWhiteSpace(row.Get("title_ar")))
            errors.Add(new RowError("title_en", "required", "Give a title in English or Arabic.", "أدخل عنوانًا بالإنجليزية أو العربية."));
        foreach (var k in new[] { "likelihood", "impact" })
            if (int.TryParse(row.Get(k), out var n) && n is < 1 or > 5) errors.Add(new RowError(k, "out_of_range", "Use a value from 1 to 5.", "استخدم قيمة من 1 إلى 5."));
        if (row.Get("status") is { } s && !Statuses.Contains(s.ToLowerInvariant()))
            errors.Add(new RowError("status", "status_invalid", "Use approved, expired or closed.", "استخدم approved أو expired أو closed."));
        if (Date(row, "start_date") is { } a && Date(row, "expiry_date") is { } b && b <= a)
            errors.Add(new RowError("expiry_date", "expiry_before_start", "The expiry date must be after the start date.", "يجب أن يكون تاريخ الانتهاء بعد تاريخ البدء."));
        return errors;
    }

    private static DateOnly? Date(ImportRow row, string key) =>
        DateOnly.TryParse(row.Get(key), CultureInfo.InvariantCulture, out var d) ? d : null;

    public string NaturalKey(ImportRow row) =>
        $"{row.Get("document_code")?.ToUpperInvariant()}|{row.Get("requester_email")?.ToLowerInvariant()}|{row.Get("start_date")}|{row.Get("title_en") ?? row.Get("title_ar")}";

    private async Task<(UserSummary? User, DocumentInfo? Doc)> ResolveAsync(ImportRow row, CancellationToken ct)
    {
        var email = row.Get("requester_email") ?? "";
        var user = (await users.FindAsync(email, 5, ct)).FirstOrDefault(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase));
        var d = row.Get("document_code") is { } code ? await docs.GetByCodeAsync(code.ToUpperInvariant(), ct) : null;
        return (user, d);
    }

    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var errors = new List<(int, RowError)>();
        foreach (var row in rows)
        {
            var (u, d) = await ResolveAsync(row, ct);
            if (d is null) errors.Add((row.RowNo, new RowError("document_code", "document_not_found", "No document has this ID.", "لا توجد وثيقة بهذا المعرّف.")));
            if (u is null) errors.Add((row.RowNo, new RowError("requester_email", "user_not_found", "No user has this e-mail.", "لا يوجد مستخدم بهذا البريد.")));
        }
        return errors;
    }

    private async Task<bool> ExistsAsync(ImportRow row, Guid userId, Guid docId, CancellationToken ct)
    {
        var start = Date(row, "start_date");
        var en = row.Get("title_en");
        var ar = row.Get("title_ar");
        return await db.Exceptions.AnyAsync(e => e.DocumentId == docId && e.RequesterId == userId && e.StartDate == start
            && (en != null ? e.TitleEn == en : e.TitleAr == ar), ct);
    }

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<string, RowOutcome>();
        foreach (var row in rows)
        {
            var (u, d) = await ResolveAsync(row, ct);
            result[NaturalKey(row)] = u is not null && d is not null && await ExistsAsync(row, u.Id, d.Id, ct) ? RowOutcome.Unchanged : RowOutcome.Create;
        }
        return result;
    }

    public Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct) => uow.ExecuteAsync(c => ApplyCoreAsync(chunk, c), ct);

    private async Task<ImportApplyResult> ApplyCoreAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        int created = 0, unchanged = 0;
        foreach (var row in chunk)
        {
            var (u, d) = await ResolveAsync(row, ct);
            if (u is null || d is null) throw new EpmsProblemException(422, "import_reference_not_found");
            if (await ExistsAsync(row, u.Id, d.Id, ct)) { unchanged++; continue; }
            var start = Date(row, "start_date")!.Value;
            var expiry = Date(row, "expiry_date")!.Value;
            var status = row.Get("status")!.ToLowerInvariant();
            var now = clock.UtcNow;
            var published = await versions.GetPublishedAsync(d.Id, ct);
            var known = published is null ? [] : await clauses.GetClausesAsync(published.Id, d.MasterLanguage, ct);
            var e = new ExceptionRecord
            {
                Id = Guid.CreateVersion7(), Code = await Codes.NextAsync(db, ct), DocumentId = d.Id, DocumentCode = d.Code, DocumentTypeCode = d.TypeCode,
                DocumentOwnerId = d.OwnerId, DocumentVersionId = published?.Id, TitleEn = row.Get("title_en"), TitleAr = row.Get("title_ar"),
                Justification = row.Get("justification")!, Likelihood = short.Parse(row.Get("likelihood")!, CultureInfo.InvariantCulture),
                Impact = short.Parse(row.Get("impact")!, CultureInfo.InvariantCulture), CompensatingControls = ExceptionCommands.Tags(Split(row.Get("controls"))),
                StartDate = start, ExpiryDate = expiry, RequestedMonths = (short)Math.Clamp(Months(start, expiry), 1, 36), Status = status,
                RequesterId = u.Id, RequesterUnitCode = u.OrgUnitCode, Imported = true, ApproverEvidence = row.Get("approvers"), CreatedAt = now,
                SubmittedAt = now, DecidedAt = now, ClosedReason = status == ExceptionStatuses.Closed ? CloseReasons.Remediated : null,
                EndedAt = status == ExceptionStatuses.Closed ? now : null,
            };
            db.Exceptions.Add(e);
            var i = 0;
            foreach (var number in Split(row.Get("clauses")).Distinct())
            {
                var match = known.FirstOrDefault(c => c.Number == number);
                db.Clauses.Add(new ExceptionClause { ExceptionId = e.Id, StableKey = match?.StableKey ?? $"legacy:{number}", ClauseNumber = number, Ord = i++ });
            }
            Timeline.Add(db, e, EventTypes.Imported, null, now, new { status, approvers = e.ApproverEvidence });
            await db.SaveChangesAsync(ct);
            audit.Record("exception.imported", "exception", e.Code, null, new { e.DocumentCode, status, approvers = e.ApproverEvidence });
            created++;
        }
        return new ImportApplyResult(created, 0, unchanged);
    }

    private static IEnumerable<string> Split(string? s) => (s ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static int Months(DateOnly a, DateOnly b) => Math.Max(1, (b.Year - a.Year) * 12 + b.Month - a.Month);
}
