using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Notifications;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Prt.Contracts;
using Epms.Modules.Prt.Domain;
using Epms.Modules.Prt.Infrastructure;
using Epms.Modules.Trn.Contracts;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Workflow.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Prt.Application;

/// <summary><paramref name="Language"/> is accepted for older clients and ignored: the language is read from the text.</summary>
public sealed record AskRequest(string? ClauseKey, string? Body, string? Language = null);
public sealed record AnswerRequest(string? Body);
public sealed record PromoteRequest(string? QEn, string? QAr, string? AEn, string? AAr);

public sealed record QuestionPerson(Guid Id, string NameEn, string? NameAr, string Initials, string AvatarColor);
public sealed record QuestionView(Guid Id, Guid DocumentId, string DocumentCode, string TitleEn, string? TitleAr, string? ClauseKey, string? ClauseNumber,
    string Body, string Language, string Status, DateTimeOffset CreatedAt, QuestionPerson? Asker, string? Answer, QuestionPerson? AnsweredBy,
    DateTimeOffset? AnsweredAt, bool Promoted, bool CanAnswer, bool CanPromote, bool RequiresArabic);

/// <summary>
/// Ask the owner (PRT-04). Who sees a question: the asker, the document owner, people the owner delegated to (M08 delegations, today) and holders of
/// <c>pub.publish_retire</c>; anyone else gets 404. Answering: the owner, a delegate or <c>pub.publish_retire</c> (403 for others who can see it, e.g.
/// the asker). Promoting to the FAQ: the owner or <c>pub.publish_retire</c>; the FAQ never names the asker.
/// </summary>
internal sealed class QuestionService(PrtDbContext db, IUnitOfWork uow, ICurrentUser me, IPermissionService permissions, IDocumentCatalogue docs,
    IDocumentVisibility visibility, IVersionQueries versions, IClauseReader clauses, IUserDirectory users, IDelegationReader delegations, ICalendar calendar,
    IFaqWriter faq, INotifier notifier, IAuditWriter audit, IOutbox outbox, IClock clock, ITenantContext tenant)
{
    private bool Admin => permissions.Has(PrtPermissions.PublishRetire);

    private static bool RequiresArabic(DocumentInfo d) => d.MasterLanguage == "ar" || d.Languages.Contains("ar");

    public async Task<QuestionView> AskAsync(Guid documentId, AskRequest r, CancellationToken ct)
    {
        var id = me.Id();
        if (!permissions.Has(PrtPermissions.Attest) && !permissions.Has(PrtPermissions.ViewPublished)) throw new EpmsProblemException(403, "forbidden");
        var d = await docs.GetAsync(documentId, ct);
        if (d is null || !await visibility.CanSeeAsync(id, documentId, ct)) throw new NotFoundException("document_not_found");
        var published = await versions.GetPublishedAsync(documentId, ct) ?? throw new EpmsProblemException(422, "document_not_published");
        var errors = new Dictionary<string, string[]>();
        if (QuestionRules.BodyError(r.Body) is { } e) errors["body"] = [e];
        string? number = null;
        var clauseKey = string.IsNullOrWhiteSpace(r.ClauseKey) ? null : r.ClauseKey.Trim();
        if (clauseKey is not null)
        {
            var clause = await clauses.GetClauseAsync(published.Id, clauseKey, d.MasterLanguage, ct);
            if (clause is null) errors["clauseKey"] = ["clause_not_found"];
            else number = clause.Number;
        }
        if (errors.Count > 0) throw new EpmsProblemException(422, "question_invalid", errors: errors);

        var q = new OwnerQuestion
        {
            Id = Guid.CreateVersion7(), DocumentId = d.Id, VersionId = published.Id, ClauseKey = clauseKey, ClauseNumber = number, AskerId = id,
            Body = r.Body!.Trim(), Language = QuestionRules.LanguageOf(r.Body!), CreatedAt = clock.UtcNow,
        };
        await uow.ExecuteAsync(async c =>
        {
            db.Questions.Add(q);
            await db.SaveChangesAsync(c);
            audit.Record("prt.question.asked", "prt.owner_question", q.Id.ToString(), after: new { document = d.Code, clause = number });
            outbox.Publish(new QuestionAsked(q.Id, d.Id, id, d.OwnerId, clauseKey));
            if (d.OwnerId != id) await NotifyAsync("question.asked", d, [d.OwnerId], "questions", q, c);
        }, ct);
        return await ViewAsync(q, d, ct);
    }

    public async Task<IReadOnlyList<QuestionView>> ListAsync(string? role, string? status, Guid? documentId, CancellationToken ct)
    {
        var id = me.Id();
        var query = db.Questions.AsNoTracking();
        if (role == "owner")
        {
            if (!Admin)
            {
                var owners = (await delegations.ActingForAsync(id, calendar.Today, ct)).Append(id).ToHashSet();
                var owned = (await docs.GetManyAsync([.. await query.Select(q => q.DocumentId).Distinct().ToListAsync(ct)], ct))
                    .Where(d => owners.Contains(d.OwnerId)).Select(d => d.Id).ToArray();
                query = query.Where(q => owned.Contains(q.DocumentId));
            }
        }
        else query = query.Where(q => q.AskerId == id);
        if (QuestionStatuses.All.Contains(status)) query = query.Where(q => q.Status == status);
        if (documentId is { } doc) query = query.Where(q => q.DocumentId == doc);
        var rows = await query.OrderByDescending(q => q.CreatedAt).Take(500).ToListAsync(ct);
        var documents = (await docs.GetManyAsync([.. rows.Select(q => q.DocumentId).Distinct()], ct)).ToDictionary(d => d.Id);
        var people = await PeopleAsync(rows.SelectMany(q => new[] { q.AskerId, q.AnsweredBy ?? Guid.Empty }), ct);
        var acting = await delegations.ActingForAsync(id, calendar.Today, ct);
        return [.. rows.Where(q => documents.ContainsKey(q.DocumentId)).Select(q => View(q, documents[q.DocumentId], people, acting))];
    }

    public async Task<QuestionView> GetAsync(Guid questionId, CancellationToken ct)
    {
        var (q, d) = await VisibleAsync(questionId, ct);
        return await ViewAsync(q, d, ct);
    }

    public async Task<QuestionView> AnswerAsync(Guid questionId, AnswerRequest r, CancellationToken ct)
    {
        var id = me.Id();
        var (found, d) = await VisibleAsync(questionId, ct);
        if (!CanAnswer(d, await delegations.ActingForAsync(id, calendar.Today, ct))) throw new EpmsProblemException(403, "forbidden");
        if (QuestionRules.AnswerError(r.Body) is { } e) throw new EpmsProblemException(422, "question_invalid", errors: new Dictionary<string, string[]> { ["body"] = [e] });
        if (found.Status != QuestionStatuses.Open) throw new EpmsProblemException(409, "question_not_open");
        OwnerQuestion q = null!;
        await uow.ExecuteAsync(async c =>
        {
            q = await db.Questions.FirstAsync(x => x.Id == questionId, c);
            if (q.Status != QuestionStatuses.Open) throw new EpmsProblemException(409, "question_not_open");
            q.Status = QuestionStatuses.Answered; q.AnswerBody = r.Body!.Trim(); q.AnsweredBy = id; q.AnsweredAt = clock.UtcNow;
            await db.SaveChangesAsync(c);
            audit.Record("prt.question.answered", "prt.owner_question", q.Id.ToString(), after: new { document = d.Code });
            outbox.Publish(new QuestionAnswered(q.Id, d.Id, q.AskerId, id));
            if (q.AskerId != id) await NotifyAsync("question.answered", d, [q.AskerId], "my-questions", q, c);
        }, ct);
        return await ViewAsync(q, d, ct);
    }

    public async Task<QuestionView> PromoteAsync(Guid questionId, PromoteRequest r, CancellationToken ct)
    {
        var id = me.Id();
        var (found, d) = await VisibleAsync(questionId, ct);
        if (!CanPromote(d)) throw new EpmsProblemException(403, "forbidden");
        if (found.Status != QuestionStatuses.Answered) throw new EpmsProblemException(409, "question_not_answered");
        if (found.PromotedFaqId is not null) throw new EpmsProblemException(409, "question_promoted");
        string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        var (qEn, qAr, aEn, aAr) = (Clean(r.QEn), Clean(r.QAr), Clean(r.AEn), Clean(r.AAr));
        var errors = new Dictionary<string, string[]>();
        void Need(string key, string? v, bool needed)
        {
            if (needed && v is null) errors[key] = ["required"];
            else if (v is { Length: > QuestionRules.FaqMax }) errors[key] = ["too_long"];
        }
        var ar = RequiresArabic(d);
        Need("qEn", qEn, true); Need("aEn", aEn, true); Need("qAr", qAr, ar); Need("aAr", aAr, ar);
        if (errors.Count > 0) throw new EpmsProblemException(422, "question_invalid", errors: errors);
        OwnerQuestion q = null!;
        await uow.ExecuteAsync(async c =>
        {
            q = await db.Questions.FirstAsync(x => x.Id == questionId, c);
            if (q.PromotedFaqId is not null) throw new EpmsProblemException(409, "question_promoted");
            var faqId = await faq.PromoteAsync(d.Id, null, qEn!, qAr, aEn!, aAr, q.Id.ToString(), c);
            q.PromotedFaqId = faqId;
            await db.SaveChangesAsync(c);
            audit.Record("prt.question.promoted", "prt.owner_question", q.Id.ToString(), after: new { document = d.Code, faq = faqId });
            outbox.Publish(new QuestionPromoted(q.Id, d.Id, faqId, id));
        }, ct);
        return await ViewAsync(q, d, ct);
    }

    // ── helpers ──

    private bool CanAnswer(DocumentInfo d, IReadOnlyCollection<Guid> actingFor) => Admin || d.OwnerId == me.Id() || actingFor.Contains(d.OwnerId);
    private bool CanPromote(DocumentInfo d) => Admin || d.OwnerId == me.Id();

    private async Task<(OwnerQuestion Q, DocumentInfo D)> VisibleAsync(Guid questionId, CancellationToken ct)
    {
        var id = me.Id();
        var q = await db.Questions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == questionId, ct) ?? throw new NotFoundException("question_not_found");
        var d = await docs.GetAsync(q.DocumentId, ct) ?? throw new NotFoundException("question_not_found");
        if (q.AskerId == id || CanAnswer(d, await delegations.ActingForAsync(id, calendar.Today, ct))) return (q, d);
        throw new NotFoundException("question_not_found");
    }

    private async Task<Dictionary<Guid, QuestionPerson>> PeopleAsync(IEnumerable<Guid> ids, CancellationToken ct) =>
        (await users.GetManyAsync([.. ids.Where(x => x != Guid.Empty).Distinct()], ct))
            .ToDictionary(u => u.Id, u => new QuestionPerson(u.Id, u.NameEn, u.NameAr, u.Initials, u.AvatarColor));

    private async Task<QuestionView> ViewAsync(OwnerQuestion q, DocumentInfo d, CancellationToken ct) =>
        View(q, d, await PeopleAsync([q.AskerId, q.AnsweredBy ?? Guid.Empty], ct), await delegations.ActingForAsync(me.Id(), calendar.Today, ct));

    private QuestionView View(OwnerQuestion q, DocumentInfo d, IReadOnlyDictionary<Guid, QuestionPerson> people, IReadOnlyCollection<Guid> actingFor)
    {
        var answerer = CanAnswer(d, actingFor);
        return new QuestionView(q.Id, d.Id, d.Code, d.TitleEn ?? d.Code, d.TitleAr, q.ClauseKey, q.ClauseNumber, q.Body, q.Language, q.Status, q.CreatedAt,
            people.GetValueOrDefault(q.AskerId), q.AnswerBody, q.AnsweredBy is { } a ? people.GetValueOrDefault(a) : null, q.AnsweredAt, q.PromotedFaqId is not null,
            answerer && q.Status == QuestionStatuses.Open, CanPromote(d) && q.Status == QuestionStatuses.Answered && q.PromotedFaqId is null, RequiresArabic(d));
    }

    private async Task NotifyAsync(string key, DocumentInfo d, IReadOnlyList<Guid> to, string action, OwnerQuestion q, CancellationToken ct)
    {
        var people = (await users.GetManyAsync([.. to, me.Id()], ct)).ToDictionary(p => p.Id);
        var fallback = tenant.Tenant?.DefaultLanguage == "ar" ? "ar" : "en";
        string Lang(Guid u) => people.TryGetValue(u, out var p) && p.PreferredLanguage is "ar" or "en" ? p.PreferredLanguage! : fallback;
        foreach (var group in to.GroupBy(Lang))
        {
            var lang = group.Key;
            var actor = people.TryGetValue(me.Id(), out var who) ? who.DisplayName(lang) : "";
            var values = new Dictionary<string, string> { ["document.title"] = d.Title(lang), ["document.id"] = d.Code };
            if (key == "question.asked")
            {
                values["employee.name"] = actor;
                values["clause.number"] = q.ClauseNumber is { } n ? $"§{n}" : "";
                values["question"] = q.Body.Length > 280 ? q.Body[..280] + "…" : q.Body;
            }
            else values["actor.name"] = actor;
            await notifier.RaiseAsync(new NotificationRequest(key, group.ToList(), new NotificationObject("document", d.Code, action), values, $"{key}:{q.Id}:{lang}"), ct);
        }
    }
}
