using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Time;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Trn.Contracts;
using Epms.Modules.Trn.Domain;
using Epms.Modules.Trn.Infrastructure;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Trn.Application;

public sealed record StartAttemptRequest(bool? Preview, string? Language);
public sealed record SubmitRequest(Dictionary<Guid, List<Guid>>? Answers);
public sealed record ExtraAttemptRequest(string? Reason);

/// <summary>The quiz runner (M11 §7.2): start serves questions without answers; submit scores, enforces attempts and binds to the version (BR-21).</summary>
internal sealed class AttemptService(TrnDbContext db, IUnitOfWork uow, TrnAccess access, IClock clock, IAuditWriter audit, IOutbox outbox,
    IAttestationReader attestations, TrnNotifier notify, IDocumentCatalogue docs)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal sealed record Usage(int Used, int Grants, bool Passed, int? BestScore, int? LastScore, Guid? PassingAttempt);

    internal static async Task<Usage> UsageAsync(TrnDbContext db, Guid userId, Guid versionId, CancellationToken ct)
    {
        var done = await db.Attempts.AsNoTracking()
            .Where(a => a.UserId == userId && a.VersionId == versionId && !a.Preview && a.SubmittedAt != null)
            .OrderBy(a => a.SubmittedAt).Select(a => new { a.Id, a.Score, a.Passed }).ToListAsync(ct);
        var grants = await db.ExtraAttempts.CountAsync(e => e.UserId == userId && e.VersionId == versionId, ct);
        var pass = done.Where(a => a.Passed == true).MaxBy(a => a.Score);
        return new Usage(done.Count, grants, pass is not null, pass?.Score ?? done.Max(a => a.Score), done.LastOrDefault()?.Score, pass?.Id);
    }

    /// <summary>Serialises starts and submits of one person on one version, so two tabs can't overrun the attempt limit.</summary>
    private Task LockAsync(Guid userId, Guid versionId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({$"trn:{userId}:{versionId}"}, 0))", ct);

    private static string Text(string en, string? ar, string lang) => lang == "ar" && !string.IsNullOrWhiteSpace(ar) ? ar! : en;

    public async Task<object> StartAsync(Guid versionId, StartAttemptRequest r, CancellationToken ct)
    {
        var (v, d) = await access.VisibleAsync(versionId, ct);
        var me = access.Me;
        var lang = r.Language == "ar" ? "ar" : "en";
        var preview = r.Preview == true;
        var z = await db.Quizzes.AsNoTracking().FirstOrDefaultAsync(q => q.VersionId == versionId, ct) ?? throw new NotFoundException("quiz_not_found");
        Guid? attestationId = null;
        if (preview)
        {
            if (!await access.CanEditAsync(versionId, ct)) throw new ForbiddenException();
        }
        else
        {
            if (z.Status != QuizStatuses.Ready) throw new EpmsProblemException(409, "quiz_not_ready");
            var open = (await attestations.OpenForUserAsync(me, ct)).FirstOrDefault(a => a.VersionId == versionId);
            attestationId = open?.AttestationId ?? throw new ForbiddenException("no_open_attestation");
        }
        // A preview serves what the reader would get, so AI drafts are left out there too.
        var items = (await QuizBuilderService.LoadAsync(db, z.Id, ct)).Where(i => !i.Q.IsPendingAi).ToList();
        if (items.Count == 0) throw new EpmsProblemException(409, "quiz_not_ready");

        Attempt? attempt = null;
        var usage = new Usage(0, 0, false, null, null, null);
        await uow.ExecuteAsync(async c =>
        {
            if (!preview)
            {
                await LockAsync(me, versionId, c);
                usage = await UsageAsync(db, me, versionId, c);
                if (usage.Passed) throw new EpmsProblemException(409, "quiz_already_passed");
                if (QuizRules.AttemptsLeft(z.AttemptsAllowed, usage.Grants, usage.Used) == 0) throw new EpmsProblemException(409, "no_attempts_left");
                // An attempt started and not submitted is served again: reloading never draws a fresh set of questions.
                attempt = await db.Attempts.AsNoTracking()
                    .Where(a => a.UserId == me && a.VersionId == versionId && !a.Preview && a.SubmittedAt == null && a.QuizId == z.Id)
                    .OrderByDescending(a => a.StartedAt).FirstOrDefaultAsync(c);
            }
            if (attempt is null)
            {
                var served = QuizRules.Draw(items.Select(i => (i.Q.Id, i.Q.Order, i.Q.InBank,
                    (IReadOnlyList<(Guid Id, int Order)>)i.O.Select(o => (o.Id, o.Order)).ToList())).ToList(), QuizBuilderService.Settings(z), Random.Shared);
                attempt = new Attempt
                {
                    Id = Guid.CreateVersion7(), QuizId = z.Id, VersionId = versionId, DocumentId = v.DocumentId, UserId = me, AttestationId = attestationId,
                    Preview = preview, StartedAt = clock.UtcNow, QuestionIds = [.. served.Select(s => s.QuestionId)], Language = lang,
                    OptionOrder = JsonSerializer.Serialize(served.ToDictionary(s => s.QuestionId.ToString(), s => s.OptionIds), Json),
                };
                db.Attempts.Add(attempt);
                await db.SaveChangesAsync(c);
            }
        }, ct);

        var a = attempt!;
        var order = JsonSerializer.Deserialize<Dictionary<Guid, List<Guid>>>(a.OptionOrder, Json) ?? [];
        var byId = items.ToDictionary(i => i.Q.Id);
        return new
        {
            attemptId = a.Id, preview, language = lang, z.PassMark,
            attemptsUsed = usage.Used,
            attemptsAllowed = z.AttemptsAllowed is { } allowed ? allowed + usage.Grants : (int?)null,
            attemptsLeft = preview ? null : QuizRules.AttemptsLeft(z.AttemptsAllowed, usage.Grants, usage.Used),
            document = new { d.Code, title = d.Title(lang) }, version = v.DisplayLabel,
            // Never the correct answers (M11 §5): text and option ids only.
            questions = a.QuestionIds.Where(byId.ContainsKey).Select(id =>
            {
                var (q, os) = byId[id];
                var opts = os.ToDictionary(o => o.Id);
                var fallback = lang == "ar" && (string.IsNullOrWhiteSpace(q.TextAr)
                    || (q.Type != QuestionTypes.TrueFalse && os.Any(o => string.IsNullOrWhiteSpace(o.TextAr))));
                return new
                {
                    q.Id, q.Type, text = Text(q.TextEn, q.TextAr, lang), fallback,
                    options = (order.TryGetValue(id, out var ids) ? ids : [.. os.Select(o => o.Id)]).Where(opts.ContainsKey)
                        .Select(oid => new { id = oid, text = Text(opts[oid].TextEn, opts[oid].TextAr, lang) }).ToList(),
                };
            }).ToList(),
        };
    }

    public async Task<object> SubmitAsync(Guid attemptId, SubmitRequest r, CancellationToken ct)
    {
        var me = access.Me;
        var head = await db.Attempts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == attemptId && a.UserId == me, ct)
            ?? throw new NotFoundException("attempt_not_found");
        if (head.SubmittedAt is not null) throw new EpmsProblemException(409, "attempt_submitted");
        var z = await db.Quizzes.AsNoTracking().FirstAsync(q => q.Id == head.QuizId, ct);
        var items = (await QuizBuilderService.LoadAsync(db, z.Id, ct)).ToDictionary(i => i.Q.Id);
        var served = head.QuestionIds.Where(items.ContainsKey)
            .Select(id => new ServedQuestion(id, items[id].Q.Type, items[id].O.Where(o => o.IsCorrect).Select(o => o.Id).ToHashSet())).ToList();
        var answers = (r.Answers ?? []).Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => (IReadOnlyList<Guid>)kv.Value);
        if (!QuizRules.Complete(served, answers)) throw new EpmsProblemException(422, "answers_incomplete");
        var (_, score) = QuizRules.Score(served, answers);
        var passed = QuizRules.Passed(score, z.PassMark);
        var correctIds = served.Where(q => QuizRules.Score([q], answers).Points == 1).Select(q => q.Id).ToArray();
        var d = await docs.GetAsync(head.DocumentId, ct) ?? throw new NotFoundException("document_not_found");

        int? left = null;
        var final = false;
        var usedAfter = 0;
        await uow.ExecuteAsync(async c =>
        {
            if (!head.Preview) await LockAsync(me, head.VersionId, c);
            var a = await db.Attempts.FirstAsync(x => x.Id == attemptId, c);
            if (a.SubmittedAt is not null) throw new EpmsProblemException(409, "attempt_submitted");
            if (!a.Preview)
            {
                var usage = await UsageAsync(db, me, a.VersionId, c);
                if (usage.Passed) throw new EpmsProblemException(409, "quiz_already_passed");
                if (QuizRules.AttemptsLeft(z.AttemptsAllowed, usage.Grants, usage.Used) == 0) throw new EpmsProblemException(409, "no_attempts_left");
                usedAfter = usage.Used + 1;
                left = QuizRules.AttemptsLeft(z.AttemptsAllowed, usage.Grants, usedAfter);
                final = !passed && left == 0;
            }
            a.SubmittedAt = clock.UtcNow; a.Score = score; a.Passed = passed; a.CorrectIds = correctIds;
            a.Answers = JsonSerializer.Serialize(answers.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value), Json);
            await db.SaveChangesAsync(c);
            if (a.Preview) return;
            audit.Record("trn.quiz.attempted", "trn.attempt", a.Id.ToString(), null, new { document = d.Code, score, passed, attempt = usedAfter });
            outbox.Publish(new QuizAttempted(a.Id, me, a.DocumentId, a.VersionId, score, passed));
            if (passed) outbox.Publish(new QuizPassed(a.Id, me, a.DocumentId, a.VersionId, score));
            if (final) outbox.Publish(new QuizFailedFinal(me, a.DocumentId, a.VersionId, usedAfter, score));
        }, ct);
        if (final) await notify.FailedFinalAsync(d, me, score, usedAfter, ct);

        // Correct answers are shown after a pass and in a preview; never while retries are left, nor after the final failure (M11 §5).
        var review = passed || head.Preview
            ? served.Select(q => new { questionId = q.Id, correct = correctIds.Contains(q.Id), correctOptionIds = q.Correct.ToList(), chosen = answers.GetValueOrDefault(q.Id) ?? [] }).ToList()
            : null;
        return new { score, passed, z.PassMark, attemptsLeft = left, final, preview = head.Preview, review };
    }
}

/// <summary>Statistics for the owner and reports holders (M11 §7.5), and the extra attempt grant (B5).</summary>
internal sealed class QuizStatsService(TrnDbContext db, IUnitOfWork uow, TrnAccess access, IClock clock, IAuditWriter audit, IUserDirectory users)
{
    public async Task<object> StatsAsync(Guid versionId, string lang, CancellationToken ct)
    {
        var (v, d) = await access.VisibleAsync(versionId, ct);
        if (!access.SeesStats(d)) throw new ForbiddenException();
        var z = await db.Quizzes.AsNoTracking().FirstOrDefaultAsync(q => q.VersionId == versionId, ct) ?? throw new NotFoundException("quiz_not_found");
        var attempts = await db.Attempts.AsNoTracking().Where(a => a.VersionId == versionId && !a.Preview && a.SubmittedAt != null)
            .Select(a => new { a.UserId, a.Score, a.Passed, a.QuestionIds, a.CorrectIds, a.SubmittedAt }).ToListAsync(ct);
        var grants = (await db.ExtraAttempts.AsNoTracking().Where(e => e.VersionId == versionId).Select(e => e.UserId).ToListAsync(ct))
            .GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        var perUser = attempts.GroupBy(a => a.UserId).Select(g => new
        {
            UserId = g.Key, Passed = g.Any(a => a.Passed == true), Used = g.Count(), Last = g.MaxBy(a => a.SubmittedAt)!,
        }).ToList();
        var finalFailures = perUser.Where(u => !u.Passed && QuizRules.AttemptsLeft(z.AttemptsAllowed, grants.GetValueOrDefault(u.UserId), u.Used) == 0)
            .OrderByDescending(u => u.Last.SubmittedAt).ToList();
        var items = await QuizBuilderService.LoadAsync(db, z.Id, ct);
        var questions = items.Where(i => !i.Q.IsPendingAi).Select(i =>
        {
            var served = attempts.Count(a => a.QuestionIds.Contains(i.Q.Id));
            var right = attempts.Count(a => a.CorrectIds?.Contains(i.Q.Id) == true);
            return new
            {
                i.Q.Id, text = lang == "ar" && !string.IsNullOrWhiteSpace(i.Q.TextAr) ? i.Q.TextAr! : i.Q.TextEn, i.Q.ClauseKey, served,
                correctPct = served == 0 ? (int?)null : (int)Math.Round(right * 100m / served, MidpointRounding.AwayFromZero),
            };
        }).ToList();
        var mostMissed = questions.Where(q => q.correctPct is not null).OrderBy(q => q.correctPct).FirstOrDefault()?.Id;
        var people = (await users.GetManyAsync(finalFailures.Select(f => f.UserId).ToList(), ct)).ToDictionary(p => p.Id);
        return new
        {
            document = new { d.Code, title = d.Title(lang) }, version = v.DisplayLabel,
            attempts = attempts.Count,
            people = perUser.Count,
            passRate = perUser.Count == 0 ? (int?)null : (int)Math.Round(perUser.Count(u => u.Passed) * 100m / perUser.Count, MidpointRounding.AwayFromZero),
            averageScore = attempts.Count == 0 ? (int?)null : (int)Math.Round((decimal)attempts.Average(a => a.Score ?? 0), MidpointRounding.AwayFromZero),
            finalFailures = finalFailures.Count,
            z.PassMark,
            questions, mostMissed,
            canGrant = access.GrantsAttempts(d),
            failures = finalFailures.Take(200).Select(f => new
            {
                f.UserId,
                name = people.TryGetValue(f.UserId, out var p) ? p.DisplayName(lang) : "",
                orgUnit = people.TryGetValue(f.UserId, out var p2) ? (lang == "ar" ? p2.OrgUnitAr ?? p2.OrgUnitEn : p2.OrgUnitEn) : null,
                attempts = f.Used, lastScore = f.Last.Score, at = f.Last.SubmittedAt,
            }).ToList(),
        };
    }

    public async Task GrantAsync(Guid versionId, Guid userId, ExtraAttemptRequest r, CancellationToken ct)
    {
        var (v, d) = await access.VisibleAsync(versionId, ct);
        if (!access.GrantsAttempts(d)) throw new ForbiddenException();
        var reason = r.Reason?.Trim() ?? "";
        if (reason.Length < 10) throw new EpmsProblemException(422, "reason_required");
        if (reason.Length > 500) throw new EpmsProblemException(422, "reason_too_long");
        await uow.ExecuteAsync(async c =>
        {
            var z = await db.Quizzes.AsNoTracking().FirstOrDefaultAsync(q => q.VersionId == versionId, c) ?? throw new NotFoundException("quiz_not_found");
            var usage = await AttemptService.UsageAsync(db, userId, versionId, c);
            if (usage.Used == 0) throw new NotFoundException("user_not_found");
            if (usage.Passed) throw new EpmsProblemException(409, "quiz_already_passed");
            if (QuizRules.AttemptsLeft(z.AttemptsAllowed, usage.Grants, usage.Used) != 0) throw new EpmsProblemException(409, "attempts_remaining");
            db.ExtraAttempts.Add(new ExtraAttempt
            {
                Id = Guid.CreateVersion7(), VersionId = versionId, UserId = userId, GrantedBy = access.Me, Reason = reason, GrantedAt = clock.UtcNow,
            });
            await db.SaveChangesAsync(c);
            audit.Record("trn.quiz.extra_attempt_granted", "iam.user", userId.ToString(), null, new { document = d.Code, version = v.DisplayLabel, reason });
        }, ct);
    }
}

/// <summary>IQuizGate for M10 (docs/14): a pass counts only on the version it was taken on (BR-21).</summary>
internal sealed class QuizGate(TrnDbContext db) : IQuizGate
{
    public async Task<QuizStatus> StatusAsync(Guid userId, Guid versionId, CancellationToken ct)
    {
        var z = await db.Quizzes.AsNoTracking().FirstOrDefaultAsync(q => q.VersionId == versionId, ct);
        if (z is null) return new QuizStatus(false, null, QuizRules.DefaultPassMark, null);
        var u = await AttemptService.UsageAsync(db, userId, versionId, ct);
        return new QuizStatus(u.Passed, u.Passed ? u.BestScore : u.LastScore, z.PassMark, u.PassingAttempt, z.Status == QuizStatuses.Ready, u.Used,
            z.AttemptsAllowed is { } a ? a + u.Grants : null);
    }
}

/// <summary>IKnowledgeCheck for the publish wizard (M09): what a reader is served, and whether the quiz is ready.</summary>
internal sealed class KnowledgeCheck(TrnDbContext db) : IKnowledgeCheck
{
    public async Task<KnowledgeCheckInfo?> GetAsync(Guid versionId, CancellationToken ct)
    {
        var z = await db.Quizzes.AsNoTracking().FirstOrDefaultAsync(q => q.VersionId == versionId, ct);
        if (z is null) return null;
        var accepted = await db.Questions.Where(q => q.QuizId == z.Id && (q.Source != AidSources.Ai || q.AcceptedBy != null))
            .Select(q => q.InBank).ToListAsync(ct);
        if (accepted.Count == 0) return null;
        var served = z.DrawFromBank && z.DrawCount is { } n ? accepted.Count(b => !b) + Math.Min(n, accepted.Count(b => b)) : accepted.Count;
        return new KnowledgeCheckInfo(z.Status == QuizStatuses.Ready, served, z.PassMark, z.AttemptsAllowed);
    }
}

/// <summary>AI question drafts from M22 (BR-20): stored unaccepted, never served.</summary>
internal sealed class QuizDraftSink(TrnDbContext db, IUnitOfWork uow, IClock clock, IVersionQueries versions) : IQuizDraftSink
{
    public async Task<IReadOnlyList<Guid>> AddDraftsAsync(Guid versionId, IReadOnlyList<QuizDraft> questions, string model, CancellationToken ct)
    {
        var v = await versions.GetAsync(versionId, ct) ?? throw new NotFoundException("version_not_found");
        var ids = new List<Guid>();
        await uow.ExecuteAsync(async c =>
        {
            var z = await db.Quizzes.FirstOrDefaultAsync(q => q.VersionId == versionId, c);
            if (z?.Frozen == true || !TrnAccess.Editable.Contains(v.Status)) throw new EpmsProblemException(409, "quiz_locked");
            var isNew = z is null;
            z ??= db.Quizzes.Add(new Quiz { Id = Guid.CreateVersion7(), VersionId = versionId, DocumentId = v.DocumentId, UpdatedAt = clock.UtcNow }).Entity;
            var next = isNew ? 0 : (await db.Questions.Where(q => q.QuizId == z.Id).MaxAsync(q => (int?)q.Order, c) ?? -1) + 1;
            foreach (var draft in questions)
            {
                var q = new Question
                {
                    Id = Guid.CreateVersion7(), QuizId = z.Id, Order = next++, Type = QuestionTypes.All.Contains(draft.Type) ? draft.Type : QuestionTypes.Single,
                    TextEn = draft.TextEn, TextAr = draft.TextAr, ClauseKey = draft.ClauseKey, Source = AidSources.Ai, AiModel = model,
                };
                db.Questions.Add(q);
                db.Options.AddRange(draft.Options.Select((o, i) => new QuestionOption
                {
                    Id = Guid.CreateVersion7(), QuestionId = q.Id, Order = i, TextEn = o.TextEn, TextAr = o.TextAr, IsCorrect = o.IsCorrect,
                }));
                ids.Add(q.Id);
            }
            z.Status = QuizStatuses.Draft; z.UpdatedAt = clock.UtcNow;
            if (!isNew) z.Version++;
            await db.SaveChangesAsync(c);
        }, ct);
        return ids;
    }
}

/// <summary>ITrainingGate (G-M11-1): LMS links of the document marked "required before acknowledgment" that the person has no completion for.</summary>
internal sealed class TrainingGate(TrnDbContext db) : Epms.Modules.Att.Contracts.ITrainingGate
{
    public Task<int> OutstandingAsync(Guid userId, Guid documentId, CancellationToken ct) =>
        db.LmsLinks.AsNoTracking().Where(l => l.DocumentId == documentId && l.RequiredBeforeAck)
            .CountAsync(l => !db.LmsCompletions.Any(c => c.LmsLinkId == l.Id && c.UserId == userId), ct);
}
