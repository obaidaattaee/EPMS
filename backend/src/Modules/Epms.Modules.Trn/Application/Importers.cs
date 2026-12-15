using System.Globalization;
using Epms.Kernel.Api;
using Epms.Kernel.Imports;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Trn.Contracts;
using Epms.Modules.Trn.Domain;
using Epms.Modules.Trn.Infrastructure;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Trn.Application;

/// <summary>Version of a document from an import row: the label given, else the newest version whose quiz can still be edited.</summary>
internal static class ImportVersions
{
    public static async Task<(DocumentInfo? Doc, DocumentVersionInfo? Version)> ResolveAsync(IDocumentCatalogue docs, IVersionQueries versions, string? code, string? label,
        bool editable, CancellationToken ct)
    {
        if (code is null) return (null, null);
        var d = await docs.GetByCodeAsync(code.ToUpperInvariant(), ct);
        if (d is null) return (null, null);
        var list = await versions.ListAsync(d.Id, ct);
        var v = label is not null
            ? list.FirstOrDefault(x => x.DisplayLabel.TrimStart('v') == label.TrimStart('v'))
            : editable ? list.Where(x => TrnAccess.Editable.Contains(x.Status)).MaxBy(x => x.CreatedAt) : list.FirstOrDefault(x => x.Status == "published");
        return (d, v);
    }
}

/// <summary>Quiz questions from a spreadsheet (SDC-24): one row per question, options separated by "|", correct options by number.</summary>
internal sealed class QuestionImporter(QuizBuilderService builder, TrnAccess access, TrnDbContext db, IDocumentCatalogue docs, IVersionQueries versions)
    : IImporter, IImportBatchRules, IImportAuthorizer
{
    public string Key => "trn.questions";
    public string LabelEn => "Quiz questions";
    public string LabelAr => "أسئلة الاختبار";
    public string Permission => "doc.edit";

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("document_code", "Document ID", "معرّف الوثيقة", true, ImportFieldType.Text, "POL-IT-0012", 40),
        new ImportField("version", "Version (blank: the working version)", "الإصدار (فارغ: إصدار العمل)", false, ImportFieldType.Text, "4.0", 20),
        new ImportField("type", "Type (single, multi, tf)", "النوع (single أو multi أو tf)", true, ImportFieldType.Text, "single", 10),
        new ImportField("question_en", "Question (English)", "السؤال (بالإنجليزية)", true, ImportFieldType.Text, "Where may you store Confidential files?", QuizRules.MaxText),
        new ImportField("question_ar", "Question (Arabic)", "السؤال (بالعربية)", false, ImportFieldType.Text, "أين يجوز حفظ الملفات السرية؟", QuizRules.MaxText),
        new ImportField("options_en", "Options (English, separated by |)", "الخيارات (بالإنجليزية، يفصل بينها |)", true, ImportFieldType.Text, "Personal cloud|USB stick|Company-approved storage", 4000),
        new ImportField("options_ar", "Options (Arabic, separated by |)", "الخيارات (بالعربية، يفصل بينها |)", false, ImportFieldType.Text, "التخزين الشخصي|ذاكرة USB|التخزين المعتمد", 4000),
        new ImportField("correct", "Correct options (numbers, separated by ,)", "الخيارات الصحيحة (أرقام يفصل بينها ,)", true, ImportFieldType.Text, "3", 40),
        new ImportField("clause_key", "Clause key", "مفتاح البند", false, ImportFieldType.Text, "c3-3", 64),
    ]);

    private static string[] Split(string? s) => s is null ? [] : s.Split('|').Select(x => x.Trim()).ToArray();

    internal static QuestionInput? ToInput(ImportRow row)
    {
        var type = row.Get("type")?.ToLowerInvariant() ?? "";
        var en = Split(row.Get("options_en"));
        var ar = Split(row.Get("options_ar"));
        var correct = new HashSet<int>();
        foreach (var part in (row.Get("correct") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 1 || n > en.Length) return null;
            correct.Add(n);
        }
        var options = en.Select((t, i) => new OptionInput(null, t, i < ar.Length && ar[i].Length > 0 ? ar[i] : null, correct.Contains(i + 1))).ToList();
        return new QuestionInput(null, type, row.Get("question_en") ?? "", row.Get("question_ar"), row.Get("clause_key"), true, options);
    }

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var input = ToInput(row);
        if (input is null) return [new RowError("correct", "correct_invalid", "List the numbers of the correct options, for example 1 or 1,3.", "اذكر أرقام الخيارات الصحيحة، مثل 1 أو 1,3.")];
        var ar = Split(row.Get("options_ar"));
        if (ar.Length > 0 && ar.Length != input.Options.Count)
            return [new RowError("options_ar", "options_mismatch", "Give as many Arabic options as English ones.", "أدخل عدد الخيارات العربية نفسه للخيارات الإنجليزية.")];
        // Arabic is checked when the row is applied (it depends on the document's languages).
        return QuizRules.QuestionErrors([input], requireArabic: false)
            .Select(e => new RowError(e.Code is "type_invalid" ? "type" : e.Code.Contains("option") ? "options_en" : "question_en", e.Code,
                $"The question is not valid: {e.Code.Replace('_', ' ')}.", $"السؤال غير صالح: {e.Code}.")).ToList();
    }

    public string NaturalKey(ImportRow row) => $"{row.Get("document_code")?.ToUpperInvariant()}|{row.Get("version")}|{row.Get("question_en")}";

    /// <summary>Edit rights on every version the file touches, checked when the dry run and the commit are requested (403 otherwise).</summary>
    public async Task AuthorizeAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var checkedIds = new HashSet<Guid>();
        foreach (var row in rows)
        {
            var (_, v) = await ImportVersions.ResolveAsync(docs, versions, row.Get("document_code"), row.Get("version"), true, ct);
            if (v is not null && checkedIds.Add(v.Id)) await access.EditorAsync(v.Id, ct);
        }
    }

    /// <summary>Unknown documents or versions, and quizzes that are locked, are row errors in the dry run.</summary>
    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var errors = new List<(int, RowError)>();
        foreach (var row in rows)
        {
            var (d, v) = await ImportVersions.ResolveAsync(docs, versions, row.Get("document_code"), row.Get("version"), true, ct);
            if (d is null) errors.Add((row.RowNo, new RowError("document_code", "document_not_found", "No document with this ID.", "لا توجد وثيقة بهذا المعرّف.")));
            else if (v is null || !TrnAccess.Editable.Contains(v.Status) || await db.Quizzes.AnyAsync(z => z.VersionId == v.Id && z.Frozen, ct))
                errors.Add((row.RowNo, new RowError("version", "quiz_locked", "This version is published or has no editable quiz.", "هذا الإصدار منشور أو لا يوجد له اختبار قابل للتعديل.")));
        }
        return errors;
    }

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<string, RowOutcome>();
        foreach (var row in rows)
        {
            var (_, v) = await ImportVersions.ResolveAsync(docs, versions, row.Get("document_code"), row.Get("version"), true, ct);
            var text = row.Get("question_en");
            var exists = v is not null && await db.Questions.AnyAsync(q => q.TextEn == text && db.Quizzes.Any(z => z.Id == q.QuizId && z.VersionId == v.Id), ct);
            result[NaturalKey(row)] = exists ? RowOutcome.Unchanged : RowOutcome.Create;
        }
        return result;
    }

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        int created = 0, unchanged = 0;
        foreach (var row in chunk)
        {
            var (d, v) = await ImportVersions.ResolveAsync(docs, versions, row.Get("document_code"), row.Get("version"), true, ct);
            if (d is null || v is null) throw new EpmsProblemException(422, "import_reference_not_found");
            if (await builder.ImportQuestionAsync(v.Id, ToInput(row)!, ct)) created++; else unchanged++;
        }
        return new ImportApplyResult(created, 0, unchanged);
    }
}

/// <summary>LMS completions from a spreadsheet (SDC-24), for learning systems that cannot call the API. Same rules as the API: idempotent by course × person × reference.</summary>
internal sealed class LmsCompletionImporter(LmsService lms, TrnDbContext db, IDocumentCatalogue docs, IUserDirectory users) : IImporter, IImportBatchRules
{
    public string Key => "trn.lms_completions";
    public string LabelEn => "Training completions";
    public string LabelAr => "إكمال التدريب";
    public string Permission => TrnPermissions.CompletionsWrite;

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("user_email", "User e-mail", "بريد المستخدم", true, ImportFieldType.Email, "sara.alqahtani@nour.example", 254),
        new ImportField("document_code", "Document ID", "معرّف الوثيقة", true, ImportFieldType.Text, "POL-IS-0001", 40),
        new ImportField("course_url", "Course address", "عنوان الدورة", true, ImportFieldType.Text, "https://lms.nour.example/courses/sec-101", 2000),
        new ImportField("completed_on", "Completed on", "تاريخ الإكمال", true, ImportFieldType.Date, "2026-11-30"),
        new ImportField("score", "Score (0–100)", "الدرجة (0–100)", false, ImportFieldType.Integer, "92"),
        new ImportField("external_ref", "LMS record ID", "معرّف السجل في نظام التعلّم", true, ImportFieldType.Text, "LMS-55812", 200),
    ]);

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        if (int.TryParse(row.Get("score"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) && s is < 0 or > 100)
            errors.Add(new RowError("score", "score_invalid", "The score is 0 to 100.", "الدرجة من 0 إلى 100."));
        if (DateOnly.TryParse(row.Get("completed_on"), CultureInfo.InvariantCulture, out var d) && d > DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1)))
            errors.Add(new RowError("completed_on", "completed_on_future", "The date is in the future.", "التاريخ في المستقبل."));
        return errors;
    }

    public string NaturalKey(ImportRow row) => $"{row.Get("course_url")}|{row.Get("user_email")?.ToLowerInvariant()}|{row.Get("external_ref")}";

    /// <summary>Unknown people and courses are row errors in the dry run.</summary>
    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var errors = new List<(int, RowError)>();
        foreach (var row in rows)
        {
            var (l, u) = await ResolveAsync(row, ct);
            if (u is null) errors.Add((row.RowNo, new RowError("user_email", "user_not_found", "No user with this e-mail.", "لا يوجد مستخدم بهذا البريد.")));
            if (l is null) errors.Add((row.RowNo, new RowError("course_url", "lms_link_not_found", "This document has no course with this address.", "لا توجد دورة بهذا العنوان لهذه الوثيقة.")));
        }
        return errors;
    }

    private async Task<(Guid? Link, Guid? User)> ResolveAsync(ImportRow row, CancellationToken ct)
    {
        var d = row.Get("document_code") is { } code ? await docs.GetByCodeAsync(code.ToUpperInvariant(), ct) : null;
        var url = row.Get("course_url");
        var link = d is null ? null : await db.LmsLinks.AsNoTracking().FirstOrDefaultAsync(l => l.DocumentId == d.Id && l.Url == url, ct);
        var email = row.Get("user_email")!;
        var user = (await users.FindAsync(email, 5, ct)).FirstOrDefault(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase));
        return (link?.Id, user?.Id);
    }

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<string, RowOutcome>();
        foreach (var row in rows)
        {
            var (l, u) = await ResolveAsync(row, ct);
            var reference = row.Get("external_ref");
            var exists = l is not null && u is not null && await db.LmsCompletions.AnyAsync(x => x.LmsLinkId == l && x.UserId == u && x.ExternalRef == reference, ct);
            result[NaturalKey(row)] = exists ? RowOutcome.Unchanged : RowOutcome.Create;
        }
        return result;
    }

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        int created = 0, unchanged = 0;
        foreach (var row in chunk)
        {
            var (l, u) = await ResolveAsync(row, ct);
            if (l is null || u is null) throw new EpmsProblemException(422, "import_reference_not_found");
            var on = DateOnly.Parse(row.Get("completed_on")!, CultureInfo.InvariantCulture);
            int? score = int.TryParse(row.Get("score"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : null;
            var (isNew, _) = await lms.CompleteAsync(new LmsCompletionRequest(l.Value, u.Value.ToString(), new DateTimeOffset(on.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero),
                score, row.Get("external_ref")), ct, fromImport: true);
            if (isNew) created++; else unchanged++;
        }
        return new ImportApplyResult(created, 0, unchanged);
    }
}

/// <summary>
/// Learning aids (TRN-01, SDC-24, <c>trn.learning_aids</c>): the summary, highlights and FAQ of a document version (blank version: the working one).
/// One row per item: kind "summary" replaces the summary, "highlight" adds a bullet (an existing identical bullet is unchanged), "faq" upserts by
/// English question. Edit rights on each version are checked like the question importer; limits are the editor's.
/// </summary>
internal sealed class LearningAidImporter(TrnAccess access, TrnDbContext db, IDocumentCatalogue docs, IVersionQueries versions, Epms.Kernel.Audit.IAuditWriter audit)
    : IImporter, IImportBatchRules, IImportAuthorizer
{
    private const string Summary = "summary", Highlight = "highlight", Faq = "faq";

    public string Key => "trn.learning_aids";
    public string LabelEn => "Learning aids (summary, highlights, FAQ)";
    public string LabelAr => "مواد التعلّم (الملخص والنقاط والأسئلة الشائعة)";
    public string Permission => "doc.edit";

    public ImportSchema Schema { get; } = new(
    [
        new ImportField("document_code", "Document ID", "معرّف الوثيقة", true, ImportFieldType.Text, "POL-IT-0012", 40),
        new ImportField("version", "Version (blank: the working version)", "الإصدار (فارغ: إصدار العمل)", false, ImportFieldType.Text, "4.0", 20),
        new ImportField("kind", "Kind (summary, highlight, faq)", "النوع (summary أو highlight أو faq)", true, ImportFieldType.Text, Faq, 20),
        new ImportField("question_en", "FAQ question (English)", "سؤال الأسئلة الشائعة (إنجليزي)", false, ImportFieldType.Text, "Can I use my own laptop?", LearningRules.FaqTextMax),
        new ImportField("question_ar", "FAQ question (Arabic)", "سؤال الأسئلة الشائعة (عربي)", false, ImportFieldType.Text, "هل يمكنني استخدام حاسوبي الشخصي؟", LearningRules.FaqTextMax),
        new ImportField("text_en", "Text or answer (English)", "النص أو الإجابة (إنجليزي)", true, ImportFieldType.Text, "Only with the company VPN.", LearningRules.FaqTextMax),
        new ImportField("text_ar", "Text or answer (Arabic)", "النص أو الإجابة (عربي)", false, ImportFieldType.Text, "فقط عبر الشبكة الافتراضية للشركة.", LearningRules.FaqTextMax),
    ]);

    private static string Kind(ImportRow r) => (r.Get("kind") ?? "").ToLowerInvariant();

    public IReadOnlyList<RowError> Validate(ImportRow row)
    {
        var errors = new List<RowError>();
        var kind = Kind(row);
        if (kind is not (Summary or Highlight or Faq))
            errors.Add(new RowError("kind", "kind_invalid", "Kind must be summary, highlight or faq.", "يجب أن يكون النوع summary أو highlight أو faq."));
        if (kind == Faq && row.Get("question_en") is null)
            errors.Add(new RowError("question_en", "text_required", "An FAQ needs an English question.", "السؤال الشائع يحتاج سؤالًا بالإنجليزية."));
        var max = kind switch { Summary => LearningRules.SummaryMax, Highlight => LearningRules.HighlightMax, _ => LearningRules.FaqTextMax };
        if ((row.Get("text_en")?.Length ?? 0) > max || (row.Get("text_ar")?.Length ?? 0) > max)
            errors.Add(new RowError("text_en", "too_long", $"The text is longer than {max} characters.", $"النص أطول من {max} حرفًا."));
        return errors;
    }

    public string NaturalKey(ImportRow row) => $"{row.Get("document_code")?.ToUpperInvariant()}|{row.Get("version")}|{Kind(row)}|" + Kind(row) switch
    {
        Faq => row.Get("question_en"),
        Highlight => row.Get("text_en"),
        _ => "",
    };

    private Task<(DocumentInfo? Doc, DocumentVersionInfo? Version)> ResolveAsync(ImportRow row, CancellationToken ct) =>
        ImportVersions.ResolveAsync(docs, versions, row.Get("document_code"), row.Get("version"), true, ct);

    public async Task AuthorizeAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var seen = new HashSet<Guid>();
        foreach (var row in rows)
            if ((await ResolveAsync(row, ct)).Version is { } v && seen.Add(v.Id)) await access.EditorAsync(v.Id, ct);
    }

    public async Task<IReadOnlyList<(int RowNo, RowError Error)>> ValidateBatchAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var errors = new List<(int, RowError)>();
        var perVersion = new Dictionary<Guid, (int Highlights, int Faqs)>();
        foreach (var row in rows)
        {
            var (d, v) = await ResolveAsync(row, ct);
            if (d is null) { errors.Add((row.RowNo, new RowError("document_code", "document_not_found", "No document with this ID.", "لا توجد وثيقة بهذا المعرّف."))); continue; }
            if (v is null) { errors.Add((row.RowNo, new RowError("version", "version_not_found", "The document has no such version.", "لا يوجد هذا الإصدار للوثيقة."))); continue; }
            if (TrnAccess.RequiresArabic(d) && row.Get("text_ar") is null || TrnAccess.RequiresArabic(d) && Kind(row) == Faq && row.Get("question_ar") is null)
                errors.Add((row.RowNo, new RowError("text_ar", "missing_translation", "This document is kept in Arabic too: give the Arabic text.", "هذه الوثيقة تُحفظ بالعربية أيضًا: أدخل النص العربي.")));
            if (!perVersion.ContainsKey(v.Id))
            {
                var aids = await db.LearningAids.AsNoTracking().Where(a => a.VersionId == v.Id && a.Source != AidSources.Ai).ToListAsync(ct);
                perVersion[v.Id] = (LearningRules.FromBullets(aids.FirstOrDefault(a => a.Kind == AidKinds.Highlights)?.TextEn).Count, aids.Count(a => a.Kind == AidKinds.Faq));
            }
        }
        foreach (var g in rows.GroupBy(r => (Doc: r.Get("document_code")?.ToUpperInvariant(), V: r.Get("version"))))
        {
            var (_, v) = await ResolveAsync(g.First(), ct);
            if (v is null || !perVersion.TryGetValue(v.Id, out var have)) continue;
            if (have.Highlights + g.Count(r => Kind(r) == Highlight) > LearningRules.HighlightsMax)
                foreach (var r in g.Where(r => Kind(r) == Highlight))
                    errors.Add((r.RowNo, new RowError("kind", "too_many", $"A version has at most {LearningRules.HighlightsMax} highlights.", $"للإصدار {LearningRules.HighlightsMax} نقاط على الأكثر.")));
            if (have.Faqs + g.Count(r => Kind(r) == Faq) > LearningRules.FaqMax)
                foreach (var r in g.Where(r => Kind(r) == Faq))
                    errors.Add((r.RowNo, new RowError("kind", "too_many", $"A version has at most {LearningRules.FaqMax} FAQs.", $"للإصدار {LearningRules.FaqMax} سؤالًا شائعًا على الأكثر.")));
        }
        return errors;
    }

    private async Task<RowOutcome> OutcomeAsync(ImportRow row, Guid versionId, CancellationToken ct)
    {
        var aids = await db.LearningAids.AsNoTracking().Where(a => a.VersionId == versionId && !(a.Source == AidSources.Ai && a.AcceptedBy == null)).ToListAsync(ct);
        var (en, ar) = (row.Get("text_en")!, row.Get("text_ar"));
        switch (Kind(row))
        {
            case Summary:
                var s = aids.FirstOrDefault(a => a.Kind == AidKinds.Summary);
                return s is null ? RowOutcome.Create : s.TextEn == en && s.TextAr == ar ? RowOutcome.Unchanged : RowOutcome.Update;
            case Highlight:
                var h = aids.FirstOrDefault(a => a.Kind == AidKinds.Highlights);
                return h is not null && LearningRules.FromBullets(h.TextEn).Contains(en) ? RowOutcome.Unchanged : RowOutcome.Create;
            default:
                var q = row.Get("question_en");
                var f = aids.FirstOrDefault(a => a.Kind == AidKinds.Faq && a.QEn == q);
                return f is null ? RowOutcome.Create : f.QAr == row.Get("question_ar") && f.TextEn == en && f.TextAr == ar ? RowOutcome.Unchanged : RowOutcome.Update;
        }
    }

    public async Task<IReadOnlyDictionary<string, RowOutcome>> ClassifyAsync(IReadOnlyList<ImportRow> rows, CancellationToken ct)
    {
        var result = new Dictionary<string, RowOutcome>();
        foreach (var row in rows)
            result[NaturalKey(row)] = (await ResolveAsync(row, ct)).Version is { } v ? await OutcomeAsync(row, v.Id, ct) : RowOutcome.Create;
        return result;
    }

    public async Task<ImportApplyResult> ApplyAsync(IReadOnlyList<ImportRow> chunk, CancellationToken ct)
    {
        int created = 0, updated = 0, unchanged = 0;
        foreach (var row in chunk)
        {
            var (d, v) = await ResolveAsync(row, ct);
            if (d is null || v is null) throw new EpmsProblemException(422, "import_reference_not_found");
            var outcome = await OutcomeAsync(row, v.Id, ct);
            if (outcome == RowOutcome.Unchanged) { unchanged++; continue; }
            var (en, ar) = (row.Get("text_en")!, row.Get("text_ar"));
            var aids = await db.LearningAids.Where(a => a.VersionId == v.Id && !(a.Source == AidSources.Ai && a.AcceptedBy == null)).ToListAsync(ct);
            switch (Kind(row))
            {
                case Summary:
                    var s = aids.FirstOrDefault(a => a.Kind == AidKinds.Summary);
                    if (s is null) db.LearningAids.Add(s = new LearningAid { Id = Guid.CreateVersion7(), VersionId = v.Id, Kind = AidKinds.Summary, Source = AidSources.Human });
                    s.TextEn = en; s.TextAr = ar;
                    break;
                case Highlight:
                    var h = aids.FirstOrDefault(a => a.Kind == AidKinds.Highlights);
                    if (h is null) db.LearningAids.Add(h = new LearningAid { Id = Guid.CreateVersion7(), VersionId = v.Id, Kind = AidKinds.Highlights, Source = AidSources.Human });
                    h.TextEn = LearningRules.ToBullets([.. LearningRules.FromBullets(h.TextEn), en]);
                    if (ar is not null) h.TextAr = LearningRules.ToBullets([.. LearningRules.FromBullets(h.TextAr), ar]);
                    break;
                default:
                    var q = row.Get("question_en");
                    var f = aids.FirstOrDefault(a => a.Kind == AidKinds.Faq && a.QEn == q);
                    if (f is null)
                        db.LearningAids.Add(f = new LearningAid
                        {
                            Id = Guid.CreateVersion7(), VersionId = v.Id, Kind = AidKinds.Faq, Source = AidSources.Human, QEn = q,
                            Order = aids.Where(a => a.Kind == AidKinds.Faq).Select(a => a.Order).DefaultIfEmpty(-1).Max() + 1,
                        });
                    f.QAr = row.Get("question_ar"); f.TextEn = en; f.TextAr = ar;
                    break;
            }
            await db.SaveChangesAsync(ct);
            audit.Record("trn.learning.imported", "ver.version", v.Id.ToString(), null, new { document = d.Code, version = v.DisplayLabel, kind = Kind(row) });
            if (outcome == RowOutcome.Create) created++; else updated++;
        }
        return new ImportApplyResult(created, updated, unchanged);
    }
}
