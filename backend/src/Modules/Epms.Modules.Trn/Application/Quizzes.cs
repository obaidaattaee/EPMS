using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Time;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Trn.Domain;
using Epms.Modules.Trn.Infrastructure;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Trn.Application;

public sealed record OptionDto(Guid? Id, string? TextEn, string? TextAr, bool IsCorrect);
public sealed record QuestionDto(Guid? Id, string? Type, string? TextEn, string? TextAr, string? ClauseKey, bool? InBank, IReadOnlyList<OptionDto>? Options);
public sealed record SettingsDto(int PassMark, int? AttemptsAllowed, bool Randomize, bool DrawFromBank, int? DrawCount);
public sealed record QuizSaveRequest(SettingsDto Settings, IReadOnlyList<QuestionDto>? Questions, long? Version);

/// <summary>The quiz builder (TRN-01, M11 §7.1): load, save with per-question validation, AI draft accept/discard, copy forward, freeze.</summary>
internal sealed class QuizBuilderService(TrnDbContext db, IUnitOfWork uow, TrnAccess access, IClock clock, IAuditWriter audit, IClauseReader clauses,
    IVersionQueries versions)
{
    internal static async Task<List<(Question Q, List<QuestionOption> O)>> LoadAsync(TrnDbContext db, Guid quizId, CancellationToken ct, bool track = false)
    {
        var qs = db.Questions.Where(q => q.QuizId == quizId);
        var questions = await (track ? qs : qs.AsNoTracking()).OrderBy(q => q.Order).ToListAsync(ct);
        var ids = questions.Select(q => q.Id).ToList();
        var os = db.Options.Where(o => ids.Contains(o.QuestionId));
        var options = (await (track ? os : os.AsNoTracking()).ToListAsync(ct)).ToLookup(o => o.QuestionId);
        return questions.Select(q => (q, options[q.Id].OrderBy(o => o.Order).ToList())).ToList();
    }

    internal static QuestionInput Input(Question q, IReadOnlyList<QuestionOption> o) =>
        new(q.Id, q.Type, q.TextEn, q.TextAr, q.ClauseKey, q.InBank, o.Select(x => new OptionInput(x.Id, x.TextEn, x.TextAr, x.IsCorrect)).ToList(), q.IsPendingAi);

    internal static QuizSettings Settings(Quiz z) => new(z.PassMark, z.AttemptsAllowed, z.Randomize, z.DrawFromBank, z.DrawCount);

    /// <summary>Ready when valid with at least one accepted question and no AI draft waiting (BR-20). Errors are those of accepted questions.</summary>
    internal static (bool Ready, IReadOnlyList<string> SettingsErrors, IReadOnlyList<QuestionError> QuestionErrors) Evaluate(Quiz z,
        IReadOnlyList<(Question Q, List<QuestionOption> O)> items, bool requireArabic)
    {
        var inputs = items.Select(i => Input(i.Q, i.O)).ToList();
        var settings = QuizRules.SettingsErrors(Settings(z), inputs.Count(i => !i.PendingAi && i.InBank));
        var errors = QuizRules.QuestionErrors(inputs, requireArabic).Where(e => e.Index < 0 || !inputs[e.Index].PendingAi).ToList();
        return (QuizRules.IsReady(inputs, settings, errors), settings, errors);
    }

    private static string? LockedReason(Quiz? z, DocumentVersionInfo v) =>
        z?.Frozen == true || !TrnAccess.Editable.Contains(v.Status) ? "quiz_locked" : null;

    public async Task<object> GetAsync(Guid versionId, string lang, CancellationToken ct)
    {
        var (v, d) = await access.EditorAsync(versionId, ct);
        var z = await db.Quizzes.AsNoTracking().FirstOrDefaultAsync(q => q.VersionId == versionId, ct);
        var items = z is null ? [] : await LoadAsync(db, z.Id, ct);
        var requireAr = TrnAccess.RequiresArabic(d);
        var (ready, settingsErrors, questionErrors) = z is null
            ? (false, (IReadOnlyList<string>)[], (IReadOnlyList<QuestionError>)[])
            : Evaluate(z, items, requireAr);
        var clauseList = (await clauses.GetClausesAsync(versionId, lang == "ar" && d.Languages.Contains("ar") ? "ar" : d.MasterLanguage, ct))
            .Where(c => !c.Heading).OrderBy(c => c.Order)
            .Select(c => new { key = c.StableKey, c.Number, text = c.Text.Length > 140 ? c.Text[..140] + "…" : c.Text }).ToList();
        // Copy forward: the version this one is based on has a quiz and this one has no questions yet.
        object? copyFrom = null;
        if (items.Count == 0 && v.BasedOnVersionId is { } prev && await db.Quizzes.AsNoTracking().FirstOrDefaultAsync(q => q.VersionId == prev, ct) is { } pz)
        {
            var n = await db.Questions.CountAsync(q => q.QuizId == pz.Id && (q.Source != AidSources.Ai || q.AcceptedBy != null), ct);
            if (n > 0) copyFrom = new { versionId = prev, label = v.BasedOnLabel is { } l ? $"v{l}" : null, questions = n };
        }
        var locked = LockedReason(z, v);
        // The newer working version (draft, in review or approved) where changes go.
        var draft = locked is null ? null
            : (await versions.ListAsync(d.Id, ct)).Where(x => x.Id != v.Id && TrnAccess.Editable.Contains(x.Status) && x.CreatedAt > v.CreatedAt).MaxBy(x => x.CreatedAt);
        return new
        {
            document = new { d.Id, d.Code, title = d.Title(lang), d.OwnerId },
            version = new { v.Id, label = v.DisplayLabel, v.Status },
            editable = locked is null,
            lockedReason = locked,
            newerDraft = draft is not null && draft.Id != v.Id ? new { versionId = draft.Id, label = draft.DisplayLabel } : null,
            requiresArabic = requireAr,
            canStats = access.SeesStats(d),
            quiz = z is null ? null : new { z.PassMark, z.AttemptsAllowed, z.Randomize, z.DrawFromBank, z.DrawCount, z.Status, z.Frozen, z.Version, z.UpdatedAt },
            ready,
            errors = new
            {
                settings = settingsErrors,
                questions = questionErrors.GroupBy(e => e.QuestionId?.ToString() ?? "").ToDictionary(g => g.Key, g => g.Select(e => e.Code).Distinct().ToList()),
            },
            questions = items.Select(i => new
            {
                i.Q.Id, i.Q.Type, i.Q.TextEn, i.Q.TextAr, i.Q.ClauseKey, i.Q.InBank, i.Q.Source, i.Q.AiModel, pending = i.Q.IsPendingAi, i.Q.AcceptedAt,
                options = i.O.Select(o => new { o.Id, o.TextEn, o.TextAr, o.IsCorrect }),
            }),
            clauses = clauseList,
            copyFrom,
        };
    }

    /// <summary>
    /// The builder for a document: the requested version, else the newest version not yet live (draft, in review or approved), else the
    /// version in force (read-only).
    /// </summary>
    public async Task<object> ForDocumentAsync(Guid documentId, Guid? versionId, string lang, CancellationToken ct)
    {
        if (versionId is { } id) return await GetAsync(id, lang, ct);
        var list = await versions.ListAsync(documentId, ct);
        var target = list.Where(v => TrnAccess.Editable.Contains(v.Status)).MaxBy(v => v.CreatedAt) ?? list.FirstOrDefault(v => v.Status == "published")
            ?? throw new NotFoundException("version_not_found");
        return await GetAsync(target.Id, lang, ct);
    }

    private async Task<Quiz> EditableQuizAsync(DocumentVersionInfo v, CancellationToken ct, bool create = true, bool importing = false)
    {
        var z = await db.Quizzes.FirstOrDefaultAsync(q => q.VersionId == v.Id, ct);
        if (LockedReason(z, v) is not null) throw new EpmsProblemException(409, "quiz_locked");
        if (z is null)
        {
            if (!create) throw new NotFoundException("quiz_not_found");
            z = new Quiz { Id = Guid.CreateVersion7(), VersionId = v.Id, DocumentId = v.DocumentId, UpdatedAt = clock.UtcNow, UpdatedBy = importing ? access.MeOrNull : access.Me };
            db.Quizzes.Add(z);
        }
        return z;
    }

    private bool IsNew(Quiz z) => db.Entry(z).State == EntityState.Added;

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>Appends one question from an import (SDC-24). False when the quiz already has a question with the same English text.</summary>
    /// <remarks>Runs in the import commit job: the importer checked edit rights on every version when the import was requested.</remarks>
    internal async Task<bool> ImportQuestionAsync(Guid versionId, QuestionInput input, CancellationToken ct)
    {
        var (v, d) = await access.TrustedAsync(versionId, ct);
        var requireAr = TrnAccess.RequiresArabic(d);
        var errors = QuizRules.QuestionErrors([input], requireAr);
        if (errors.Count > 0) throw new EpmsProblemException(422, "quiz_invalid", new Dictionary<string, string[]> { ["question"] = errors.Select(e => e.Code).ToArray() });
        return await uow.ExecuteAsync(async c =>
        {
            var z = await EditableQuizAsync(v, c, importing: true);
            var isNew = IsNew(z);
            if (!isNew && await db.Questions.AnyAsync(q => q.QuizId == z.Id && q.TextEn == input.TextEn, c)) return false;
            var order = isNew ? 0 : (await db.Questions.Where(q => q.QuizId == z.Id).MaxAsync(q => (int?)q.Order, c) ?? -1) + 1;
            var q = new Question
            {
                Id = Guid.CreateVersion7(), QuizId = z.Id, Order = order, Type = input.Type, TextEn = input.TextEn, TextAr = input.TextAr, ClauseKey = input.ClauseKey,
                InBank = input.InBank, Source = AidSources.Human,
            };
            db.Questions.Add(q);
            for (var j = 0; j < input.Options.Count; j++)
            {
                var o = input.Options[j];
                db.Options.Add(new QuestionOption { Id = Guid.CreateVersion7(), QuestionId = q.Id, Order = j, TextEn = o.TextEn, TextAr = o.TextAr, IsCorrect = o.IsCorrect });
            }
            await db.SaveChangesAsync(c);
            var (ready, _, _) = Evaluate(z, await LoadAsync(db, z.Id, c), requireAr);
            z.Status = ready ? QuizStatuses.Ready : QuizStatuses.Draft;
            z.UpdatedAt = clock.UtcNow; z.UpdatedBy = access.MeOrNull ?? z.UpdatedBy;
            await db.SaveChangesAsync(c);
            audit.Record("trn.question.imported", "trn.quiz", z.Id.ToString(), null, new { document = d.Code, version = v.DisplayLabel, question = input.TextEn });
            return true;
        }, ct);
    }

    public async Task<object> SaveAsync(Guid versionId, QuizSaveRequest r, string lang, CancellationToken ct)
    {
        var (v, d) = await access.EditorAsync(versionId, ct);
        var requireAr = TrnAccess.RequiresArabic(d);
        if (r.Settings is null) throw new EpmsProblemException(422, "quiz_invalid");
        await uow.ExecuteAsync(async c =>
        {
            var z = await EditableQuizAsync(v, c);
            if (!IsNew(z) && r.Version is { } expected && z.Version != expected) throw new EpmsProblemException(409, "concurrency_conflict");
            var existing = IsNew(z) ? [] : await LoadAsync(db, z.Id, c, track: true);
            var byId = existing.ToDictionary(e => e.Q.Id);

            // Ids the quiz doesn't own are new questions; AI drafts keep their source and review state.
            var incoming = (r.Questions ?? []).Select(q => (Dto: q, Old: q.Id is { } id && byId.TryGetValue(id, out var e) ? e : default)).ToList();
            var inputs = incoming.Select(x => new QuestionInput(x.Old.Q?.Id, x.Dto.Type ?? QuestionTypes.Single, (x.Dto.TextEn ?? "").Trim(), Clean(x.Dto.TextAr),
                Clean(x.Dto.ClauseKey), x.Dto.InBank ?? true,
                (x.Dto.Options ?? []).Select(o => new OptionInput(o.Id, (o.TextEn ?? "").Trim(), Clean(o.TextAr), o.IsCorrect)).ToList(),
                x.Old.Q?.IsPendingAi == true)).ToList();
            var settings = new QuizSettings(r.Settings.PassMark, r.Settings.AttemptsAllowed, r.Settings.Randomize, r.Settings.DrawFromBank,
                r.Settings.DrawFromBank ? r.Settings.DrawCount : null);
            var settingsErrors = QuizRules.SettingsErrors(settings, inputs.Count(i => !i.PendingAi && i.InBank));
            // Accepted questions must be valid to save; AI drafts are checked when someone accepts them.
            var questionErrors = QuizRules.QuestionErrors(inputs, requireAr).Where(e => e.Index < 0 || !inputs[e.Index].PendingAi).ToList();
            if (settingsErrors.Count > 0 || questionErrors.Count > 0)
            {
                var errors = new Dictionary<string, string[]>();
                if (settingsErrors.Count > 0) errors["settings"] = [.. settingsErrors];
                foreach (var g in questionErrors.GroupBy(e => e.Index)) errors[g.Key < 0 ? "questions" : $"questions[{g.Key}]"] = [.. g.Select(e => e.Code).Distinct()];
                throw new EpmsProblemException(422, "quiz_invalid", errors);
            }

            z.PassMark = settings.PassMark; z.AttemptsAllowed = settings.AttemptsAllowed; z.Randomize = settings.Randomize;
            z.DrawFromBank = settings.DrawFromBank; z.DrawCount = settings.DrawCount;
            var keep = incoming.Where(x => x.Old.Q is not null).Select(x => x.Old.Q!.Id).ToHashSet();
            foreach (var gone in existing.Where(e => !keep.Contains(e.Q.Id)))
            {
                db.Options.RemoveRange(gone.O);
                db.Questions.Remove(gone.Q);
            }
            for (var i = 0; i < inputs.Count; i++)
            {
                var input = inputs[i];
                var old = incoming[i].Old;
                var q = old.Q ?? new Question { Id = Guid.CreateVersion7(), QuizId = z.Id, Source = AidSources.Human };
                if (old.Q is null) db.Questions.Add(q);
                q.Order = i; q.Type = input.Type; q.TextEn = input.TextEn; q.TextAr = input.TextAr; q.ClauseKey = input.ClauseKey; q.InBank = input.InBank;
                var oldOptions = old.O?.ToDictionary(o => o.Id) ?? [];
                var keptOptions = new HashSet<Guid>();
                for (var j = 0; j < input.Options.Count; j++)
                {
                    var oi = input.Options[j];
                    var o = oi.Id is { } oid && oldOptions.TryGetValue(oid, out var found) ? found : null;
                    if (o is null) { o = new QuestionOption { Id = Guid.CreateVersion7(), QuestionId = q.Id }; db.Options.Add(o); }
                    keptOptions.Add(o.Id);
                    o.Order = j; o.TextEn = oi.TextEn; o.TextAr = oi.TextAr; o.IsCorrect = oi.IsCorrect;
                }
                db.Options.RemoveRange(oldOptions.Values.Where(o => !keptOptions.Contains(o.Id)));
            }
            z.Status = QuizRules.IsReady(inputs, settingsErrors, questionErrors) ? QuizStatuses.Ready : QuizStatuses.Draft;
            z.UpdatedAt = clock.UtcNow; z.UpdatedBy = access.Me;
            if (!IsNew(z)) z.Version++;
            await db.SaveChangesAsync(c);
            audit.Record("trn.quiz.saved", "trn.quiz", z.Id.ToString(), null,
                new { document = d.Code, version = v.DisplayLabel, questions = inputs.Count, z.PassMark, z.AttemptsAllowed, z.Status });
        }, ct);
        return await GetAsync(versionId, lang, ct);
    }

    /// <summary>Accept an AI draft (BR-20): it must be valid like any question; the acceptor is recorded and audited.</summary>
    public async Task<object> AcceptAsync(Guid versionId, Guid questionId, string lang, CancellationToken ct)
    {
        var (v, d) = await access.EditorAsync(versionId, ct);
        await uow.ExecuteAsync(async c =>
        {
            var z = await EditableQuizAsync(v, c, create: false);
            var items = await LoadAsync(db, z.Id, c, track: true);
            var index = items.FindIndex(i => i.Q.Id == questionId);
            if (index < 0) throw new NotFoundException("question_not_found");
            var (q, os) = items[index];
            if (!q.IsPendingAi) throw new EpmsProblemException(409, "question_not_draft");
            var errors = QuizRules.QuestionErrors([Input(q, os) with { PendingAi = false }], TrnAccess.RequiresArabic(d));
            if (errors.Count > 0)
                throw new EpmsProblemException(422, "quiz_invalid", new Dictionary<string, string[]> { [$"questions[{index}]"] = [.. errors.Select(e => e.Code).Distinct()] });
            q.AcceptedBy = access.Me; q.AcceptedAt = clock.UtcNow;
            z.Status = Evaluate(z, items, TrnAccess.RequiresArabic(d)).Ready ? QuizStatuses.Ready : QuizStatuses.Draft;
            z.UpdatedAt = clock.UtcNow; z.UpdatedBy = access.Me; z.Version++;
            await db.SaveChangesAsync(c);
            audit.Record("trn.question.accepted", "trn.question", questionId.ToString(), null, new { document = d.Code, version = v.DisplayLabel, model = q.AiModel });
        }, ct);
        return await GetAsync(versionId, lang, ct);
    }

    public async Task<object> DiscardAsync(Guid versionId, Guid questionId, string lang, CancellationToken ct)
    {
        var (v, d) = await access.EditorAsync(versionId, ct);
        await uow.ExecuteAsync(async c =>
        {
            var z = await EditableQuizAsync(v, c, create: false);
            var items = await LoadAsync(db, z.Id, c, track: true);
            var index = items.FindIndex(i => i.Q.Id == questionId);
            if (index < 0) throw new NotFoundException("question_not_found");
            var (q, os) = items[index];
            if (!q.IsPendingAi) throw new EpmsProblemException(409, "question_not_draft");
            db.Options.RemoveRange(os);
            db.Questions.Remove(q);
            items.RemoveAt(index);
            z.Status = Evaluate(z, items, TrnAccess.RequiresArabic(d)).Ready ? QuizStatuses.Ready : QuizStatuses.Draft;
            z.UpdatedAt = clock.UtcNow; z.UpdatedBy = access.Me; z.Version++;
            await db.SaveChangesAsync(c);
            audit.Record("trn.question.discarded", "trn.question", questionId.ToString(), null, new { document = d.Code, version = v.DisplayLabel, model = q.AiModel });
        }, ct);
        return await GetAsync(versionId, lang, ct);
    }

    /// <summary>Copy the settings and accepted questions of another version of the same document. Attempts are never copied (BR-21).</summary>
    public async Task<object> CopyFromAsync(Guid versionId, Guid fromVersionId, string lang, CancellationToken ct)
    {
        var (v, d) = await access.EditorAsync(versionId, ct);
        var (from, _) = await access.VisibleAsync(fromVersionId, ct);
        if (from.DocumentId != v.DocumentId || from.Id == v.Id) throw new EpmsProblemException(422, "version_invalid");
        await uow.ExecuteAsync(async c =>
        {
            var source = await db.Quizzes.AsNoTracking().FirstOrDefaultAsync(q => q.VersionId == fromVersionId, c) ?? throw new NotFoundException("quiz_not_found");
            var z = await EditableQuizAsync(v, c);
            if (!IsNew(z))
                foreach (var (oq, oo) in await LoadAsync(db, z.Id, c, track: true)) { db.Options.RemoveRange(oo); db.Questions.Remove(oq); }
            z.PassMark = source.PassMark; z.AttemptsAllowed = source.AttemptsAllowed; z.Randomize = source.Randomize;
            z.DrawFromBank = source.DrawFromBank; z.DrawCount = source.DrawCount;
            var copied = new List<(Question Q, List<QuestionOption> O)>();
            foreach (var (q, os) in (await LoadAsync(db, source.Id, c)).Where(i => !i.Q.IsPendingAi))
            {
                var nq = new Question
                {
                    Id = Guid.CreateVersion7(), QuizId = z.Id, Order = q.Order, Type = q.Type, TextEn = q.TextEn, TextAr = q.TextAr, ClauseKey = q.ClauseKey,
                    InBank = q.InBank, Source = q.Source, AiModel = q.AiModel, AcceptedBy = q.AcceptedBy, AcceptedAt = q.AcceptedAt,
                };
                var nos = os.Select(o => new QuestionOption { Id = Guid.CreateVersion7(), QuestionId = nq.Id, Order = o.Order, TextEn = o.TextEn, TextAr = o.TextAr, IsCorrect = o.IsCorrect }).ToList();
                db.Questions.Add(nq); db.Options.AddRange(nos);
                copied.Add((nq, nos));
            }
            z.Status = Evaluate(z, copied, TrnAccess.RequiresArabic(d)).Ready ? QuizStatuses.Ready : QuizStatuses.Draft;
            z.UpdatedAt = clock.UtcNow; z.UpdatedBy = access.Me;
            if (!IsNew(z)) z.Version++;
            await db.SaveChangesAsync(c);
            audit.Record("trn.quiz.copied", "trn.quiz", z.Id.ToString(), null, new { document = d.Code, from = from.DisplayLabel, to = v.DisplayLabel, questions = copied.Count });
        }, ct);
        return await GetAsync(versionId, lang, ct);
    }

    /// <summary>The quiz of a published version is frozen (B5, enforced by a trigger from then on).</summary>
    public async Task FreezeAsync(Guid versionId, CancellationToken ct) =>
        await uow.ExecuteAsync(async c =>
        {
            var z = await db.Quizzes.FirstOrDefaultAsync(q => q.VersionId == versionId && !q.Frozen, c);
            if (z is null) return;
            z.Frozen = true; z.UpdatedAt = clock.UtcNow;
            await db.SaveChangesAsync(c);
        }, ct);
}

internal sealed class FreezeOnPublishHandler(QuizBuilderService s) : IIntegrationEventHandler<VersionPublished>
{
    public Task HandleAsync(VersionPublished evt, CancellationToken ct) => s.FreezeAsync(evt.VersionId, ct);
}
