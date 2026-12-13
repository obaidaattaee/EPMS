using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Trn.Contracts;
using Epms.Modules.Trn.Domain;
using Epms.Modules.Trn.Infrastructure;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Trn.Application;

public sealed record BilingualText(string? En, string? Ar);
public sealed record BilingualList(IReadOnlyList<string>? En, IReadOnlyList<string>? Ar);
public sealed record FaqDto(Guid? Id, string? QEn, string? QAr, string? AEn, string? AAr);
public sealed record LearningSaveRequest(BilingualText? Summary, BilingualList? Highlights, IReadOnlyList<FaqDto>? Faqs);
public sealed record LmsLinkRequest(string? TitleEn, string? TitleAr, string? Url, string? Kind, bool RequiredBeforeAck);
public sealed record LmsCompletionRequest(Guid LinkId, string? UserRef, DateTimeOffset? CompletedAt, int? Score, string? ExternalRef);

/// <summary>Summary, highlights and FAQ per version (TRN-02, M11 §7.3/7.4) and LMS links (TRN-03).</summary>
internal sealed class LearningService(TrnDbContext db, IUnitOfWork uow, TrnAccess access, IClock clock, IAuditWriter audit, IVersionQueries versions)
{
    private static string Pick(string en, string? ar, string lang) => lang == "ar" && !string.IsNullOrWhiteSpace(ar) ? ar! : en;

    /// <summary>
    /// The reader view: accepted aids only, in the content language with English as the fallback, the document's LMS links and my completions.
    /// <paramref name="versionId"/> may be a document's published version; aids of a version that has none fall back to nothing.
    /// </summary>
    public async Task<object> ReadAsync(Guid versionId, string lang, CancellationToken ct)
    {
        var (v, d) = await access.VisibleAsync(versionId, ct);
        var aids = await db.LearningAids.AsNoTracking().Where(a => a.VersionId == versionId).OrderBy(a => a.Kind).ThenBy(a => a.Order).ToListAsync(ct);
        var visible = aids.Where(a => !a.IsPendingAi).ToList();
        var summary = visible.FirstOrDefault(a => a.Kind == AidKinds.Summary);
        var highlights = visible.FirstOrDefault(a => a.Kind == AidKinds.Highlights);
        var me = access.Me;
        var links = await db.LmsLinks.AsNoTracking().Where(l => l.DocumentId == d.Id).OrderBy(l => l.CreatedAt).ToListAsync(ct);
        var linkIds = links.Select(l => l.Id).ToList();
        var done = (await db.LmsCompletions.AsNoTracking().Where(c => c.UserId == me && linkIds.Contains(c.LmsLinkId)).ToListAsync(ct))
            .GroupBy(c => c.LmsLinkId).ToDictionary(g => g.Key, g => g.MaxBy(c => c.CompletedAt)!);
        var arMissing = lang == "ar" && visible.Any(a => string.IsNullOrWhiteSpace(a.TextAr) || (a.Kind == AidKinds.Faq && string.IsNullOrWhiteSpace(a.QAr)));
        return new
        {
            versionId = v.Id, language = lang, fallback = arMissing,
            summary = summary is null ? null : new { text = Pick(summary.TextEn, summary.TextAr, lang), summary.Source, ai = summary.Source == AidSources.Ai },
            highlights = highlights is null ? null : new
            {
                items = LearningRules.FromBullets(Pick(highlights.TextEn, highlights.TextAr, lang)), highlights.Source, ai = highlights.Source == AidSources.Ai,
            },
            faqs = visible.Where(a => a.Kind == AidKinds.Faq).Select(a => new
            {
                a.Id, question = Pick(a.QEn ?? "", a.QAr, lang), answer = Pick(a.TextEn, a.TextAr, lang), promoted = a.Source == AidSources.PromotedQuestion,
            }).ToList(),
            training = links.Select(l => new
            {
                l.Id, title = Pick(l.TitleEn, l.TitleAr, lang), l.Url, l.Kind, l.RequiredBeforeAck,
                completedAt = done.TryGetValue(l.Id, out var c) ? c.CompletedAt : (DateTimeOffset?)null,
            }).ToList(),
        };
    }

    /// <summary>The editor view: everything, both languages, AI drafts with their review state.</summary>
    public async Task<object> EditorAsync(Guid versionId, CancellationToken ct)
    {
        var (v, d) = await access.EditorAsync(versionId, ct);
        var aids = await db.LearningAids.AsNoTracking().Where(a => a.VersionId == versionId).OrderBy(a => a.Order).ToListAsync(ct);
        object? Block(string kind, bool pending) => aids.FirstOrDefault(a => a.Kind == kind && a.IsPendingAi == pending) is { } a
            ? new { a.Id, en = a.TextEn, ar = a.TextAr, a.Source, a.AiModel, pending, a.AcceptedAt } : null;
        object? List(string kind, bool pending) => aids.FirstOrDefault(a => a.Kind == kind && a.IsPendingAi == pending) is { } a
            ? new { a.Id, en = LearningRules.FromBullets(a.TextEn), ar = LearningRules.FromBullets(a.TextAr), a.Source, a.AiModel, pending, a.AcceptedAt } : null;
        var links = await db.LmsLinks.AsNoTracking().Where(l => l.DocumentId == d.Id).OrderBy(l => l.CreatedAt).ToListAsync(ct);
        return new
        {
            versionId = v.Id, version = v.DisplayLabel, requiresArabic = TrnAccess.RequiresArabic(d),
            summary = Block(AidKinds.Summary, false), summaryDraft = Block(AidKinds.Summary, true),
            highlights = List(AidKinds.Highlights, false), highlightsDraft = List(AidKinds.Highlights, true),
            faqs = aids.Where(a => a.Kind == AidKinds.Faq).Select(a => new { a.Id, qEn = a.QEn, qAr = a.QAr, aEn = a.TextEn, aAr = a.TextAr, a.Source }).ToList(),
            links = links.Select(l => new { l.Id, l.TitleEn, l.TitleAr, l.Url, l.Kind, l.RequiredBeforeAck }).ToList(),
            limits = new { summary = LearningRules.SummaryMax, highlights = LearningRules.HighlightsMax, highlight = LearningRules.HighlightMax, faqs = LearningRules.FaqMax },
        };
    }

    public async Task<object> SaveAsync(Guid versionId, LearningSaveRequest r, CancellationToken ct)
    {
        var (v, d) = await access.EditorAsync(versionId, ct);
        var requireAr = TrnAccess.RequiresArabic(d);
        string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        var errors = new Dictionary<string, string[]>();
        void Err(string key, string code) => errors[key] = [.. (errors.GetValueOrDefault(key) ?? []).Append(code).Distinct()];

        var sumEn = Clean(r.Summary?.En); var sumAr = Clean(r.Summary?.Ar);
        if ((sumEn?.Length ?? 0) > LearningRules.SummaryMax || (sumAr?.Length ?? 0) > LearningRules.SummaryMax) Err("summary", "too_long");
        if (sumEn is null && sumAr is not null) Err("summary", "text_required");
        if (requireAr && sumEn is not null && sumAr is null) Err("summary", "missing_translation:ar");

        var hlEn = (r.Highlights?.En ?? []).Select(Clean).OfType<string>().ToList();
        var hlAr = (r.Highlights?.Ar ?? []).Select(Clean).OfType<string>().ToList();
        if (hlEn.Count > LearningRules.HighlightsMax || hlAr.Count > LearningRules.HighlightsMax) Err("highlights", "too_many");
        if (hlEn.Concat(hlAr).Any(h => h.Length > LearningRules.HighlightMax)) Err("highlights", "too_long");
        if (hlEn.Count == 0 && hlAr.Count > 0) Err("highlights", "text_required");
        if (requireAr && hlEn.Count > 0 && hlAr.Count != hlEn.Count) Err("highlights", "missing_translation:ar");

        var faqs = (r.Faqs ?? []).Select(f => (f.Id, QEn: Clean(f.QEn), QAr: Clean(f.QAr), AEn: Clean(f.AEn), AAr: Clean(f.AAr))).ToList();
        if (faqs.Count > LearningRules.FaqMax) Err("faqs", "too_many");
        for (var i = 0; i < faqs.Count; i++)
        {
            var f = faqs[i];
            if (f.QEn is null || f.AEn is null) Err($"faqs[{i}]", "text_required");
            if (new[] { f.QEn, f.QAr, f.AEn, f.AAr }.Any(s => (s?.Length ?? 0) > LearningRules.FaqTextMax)) Err($"faqs[{i}]", "too_long");
            if (requireAr && (f.QAr is null || f.AAr is null)) Err($"faqs[{i}]", "missing_translation:ar");
        }
        if (errors.Count > 0) throw new EpmsProblemException(422, "learning_invalid", errors);

        await uow.ExecuteAsync(async c =>
        {
            var existing = await db.LearningAids.Where(a => a.VersionId == versionId).ToListAsync(c);
            void Upsert(string kind, string? en, string? ar)
            {
                var row = existing.FirstOrDefault(a => a.Kind == kind && !a.IsPendingAi);
                if (en is null) { if (row is not null) db.LearningAids.Remove(row); return; }
                if (row is null) db.LearningAids.Add(row = new LearningAid { Id = Guid.CreateVersion7(), VersionId = versionId, Kind = kind, Source = AidSources.Human });
                // Editing an accepted AI text keeps its origin (the caption says the owner approved it).
                row.TextEn = en; row.TextAr = ar;
            }
            Upsert(AidKinds.Summary, sumEn, sumAr);
            Upsert(AidKinds.Highlights, hlEn.Count == 0 ? null : LearningRules.ToBullets(hlEn), hlAr.Count == 0 ? null : LearningRules.ToBullets(hlAr));
            var oldFaqs = existing.Where(a => a.Kind == AidKinds.Faq).ToDictionary(a => a.Id);
            var kept = new HashSet<Guid>();
            for (var i = 0; i < faqs.Count; i++)
            {
                var f = faqs[i];
                var row = f.Id is { } id && oldFaqs.TryGetValue(id, out var found) ? found : null;
                if (row is null) db.LearningAids.Add(row = new LearningAid { Id = Guid.CreateVersion7(), VersionId = versionId, Kind = AidKinds.Faq, Source = AidSources.Human });
                kept.Add(row.Id);
                row.Order = i; row.QEn = f.QEn; row.QAr = f.QAr; row.TextEn = f.AEn!; row.TextAr = f.AAr;
            }
            db.LearningAids.RemoveRange(oldFaqs.Values.Where(a => !kept.Contains(a.Id)));
            await db.SaveChangesAsync(c);
            audit.Record("trn.learning.saved", "ver.version", versionId.ToString(), null,
                new { document = d.Code, version = v.DisplayLabel, summary = sumEn is not null, highlights = hlEn.Count, faqs = faqs.Count });
        }, ct);
        return await EditorAsync(versionId, ct);
    }

    /// <summary>Accept an AI-drafted summary or highlights (BR-20): it replaces the current text of that kind.</summary>
    public async Task<object> AcceptAsync(Guid aidId, CancellationToken ct)
    {
        var aid = await db.LearningAids.AsNoTracking().FirstOrDefaultAsync(a => a.Id == aidId, ct) ?? throw new NotFoundException("learning_aid_not_found");
        var (v, d) = await access.EditorAsync(aid.VersionId, ct);
        if (!aid.IsPendingAi) throw new EpmsProblemException(409, "learning_aid_not_draft");
        if (TrnAccess.RequiresArabic(d) && string.IsNullOrWhiteSpace(aid.TextAr))
            throw new EpmsProblemException(422, "learning_invalid", new Dictionary<string, string[]> { [aid.Kind] = ["missing_translation:ar"] });
        await uow.ExecuteAsync(async c =>
        {
            var rows = await db.LearningAids.Where(a => a.VersionId == aid.VersionId && a.Kind == aid.Kind).ToListAsync(c);
            db.LearningAids.RemoveRange(rows.Where(a => a.Id != aidId && !a.IsPendingAi));
            var row = rows.First(a => a.Id == aidId);
            row.AcceptedBy = access.Me; row.AcceptedAt = clock.UtcNow;
            await db.SaveChangesAsync(c);
            audit.Record("trn.learning.accepted", "trn.learning_aid", aidId.ToString(), null, new { document = d.Code, version = v.DisplayLabel, aid.Kind, model = aid.AiModel });
        }, ct);
        return await EditorAsync(aid.VersionId, ct);
    }

    public async Task<object> DiscardAsync(Guid aidId, CancellationToken ct)
    {
        var aid = await db.LearningAids.AsNoTracking().FirstOrDefaultAsync(a => a.Id == aidId, ct) ?? throw new NotFoundException("learning_aid_not_found");
        var (v, d) = await access.EditorAsync(aid.VersionId, ct);
        if (!aid.IsPendingAi) throw new EpmsProblemException(409, "learning_aid_not_draft");
        await uow.ExecuteAsync(async c =>
        {
            db.LearningAids.Remove(await db.LearningAids.FirstAsync(a => a.Id == aidId, c));
            await db.SaveChangesAsync(c);
            audit.Record("trn.learning.discarded", "trn.learning_aid", aidId.ToString(), null, new { document = d.Code, version = v.DisplayLabel, aid.Kind, model = aid.AiModel });
        }, ct);
        return await EditorAsync(aid.VersionId, ct);
    }

    /// <summary>The version whose aids a reader sees for a document: the published one, else none.</summary>
    public async Task<Guid?> PublishedVersionAsync(Guid documentId, CancellationToken ct) => (await versions.GetPublishedAsync(documentId, ct))?.Id;
}

/// <summary>LMS links per document and completion ingest from the LMS (TRN-03).</summary>
internal sealed class LmsService(TrnDbContext db, IUnitOfWork uow, TrnAccess access, IClock clock, IAuditWriter audit, IOutbox outbox,
    IPermissionService permissions, IUserDirectory users, IDocumentCatalogue docs, IVersionQueries versions)
{
    private async Task<DocumentInfo> EditableDocumentAsync(Guid documentId, CancellationToken ct)
    {
        var d = await docs.GetForUserAsync(documentId, ct) ?? throw new NotFoundException("document_not_found");
        // Edit rights on the document: through its working draft or published version.
        var v = await versions.GetDraftAsync(documentId, ct) ?? await versions.GetPublishedAsync(documentId, ct) ?? throw new NotFoundException("document_not_found");
        if (!await access.CanEditAsync(v.Id, ct)) throw new ForbiddenException();
        return d;
    }

    public async Task<object> ListAsync(Guid documentId, CancellationToken ct)
    {
        await EditableDocumentAsync(documentId, ct);
        var links = await db.LmsLinks.AsNoTracking().Where(l => l.DocumentId == documentId).OrderBy(l => l.CreatedAt).ToListAsync(ct);
        return new { items = links.Select(l => new { l.Id, l.TitleEn, l.TitleAr, l.Url, l.Kind, l.RequiredBeforeAck }) };
    }

    public async Task<object> AddAsync(Guid documentId, LmsLinkRequest r, CancellationToken ct)
    {
        var d = await EditableDocumentAsync(documentId, ct);
        var title = r.TitleEn?.Trim() ?? "";
        var url = r.Url?.Trim() ?? "";
        var kind = r.Kind ?? LmsKinds.Url;
        var errors = new Dictionary<string, string[]>();
        if (title.Length is < 3 or > 200) errors["titleEn"] = ["title_required"];
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || url.Length > 2000) errors["url"] = ["url_invalid"];
        // LTI 1.3 launches need the M20 registration; until then only plain links are accepted.
        if (kind != LmsKinds.Url) errors["kind"] = ["lti_unavailable"];
        if (TrnAccess.RequiresArabic(d) && string.IsNullOrWhiteSpace(r.TitleAr)) errors["titleAr"] = ["missing_translation:ar"];
        if (errors.Count > 0) throw new EpmsProblemException(422, "lms_link_invalid", errors);
        var link = new LmsLink
        {
            Id = Guid.CreateVersion7(), DocumentId = documentId, TitleEn = title, TitleAr = string.IsNullOrWhiteSpace(r.TitleAr) ? null : r.TitleAr.Trim(),
            Url = url, Kind = kind, RequiredBeforeAck = r.RequiredBeforeAck, CreatedAt = clock.UtcNow,
        };
        await uow.ExecuteAsync(async c =>
        {
            db.LmsLinks.Add(link);
            await db.SaveChangesAsync(c);
            audit.Record("trn.lms_link.added", "lib.document", documentId.ToString(), null, new { document = d.Code, link.TitleEn, link.Url });
        }, ct);
        return new { link.Id, link.TitleEn, link.TitleAr, link.Url, link.Kind, link.RequiredBeforeAck };
    }

    public async Task RemoveAsync(Guid documentId, Guid linkId, CancellationToken ct)
    {
        var d = await EditableDocumentAsync(documentId, ct);
        await uow.ExecuteAsync(async c =>
        {
            var link = await db.LmsLinks.FirstOrDefaultAsync(l => l.Id == linkId && l.DocumentId == documentId, c) ?? throw new NotFoundException("lms_link_not_found");
            // Links with recorded completions stay (the completions are evidence); they can't be removed.
            if (await db.LmsCompletions.AnyAsync(x => x.LmsLinkId == linkId, c)) throw new EpmsProblemException(409, "lms_link_has_completions");
            db.LmsLinks.Remove(link);
            await db.SaveChangesAsync(c);
            audit.Record("trn.lms_link.removed", "lib.document", documentId.ToString(), null, new { document = d.Code, link.TitleEn });
        }, ct);
    }

    /// <summary>Completion from the LMS (idempotent on link + person + external reference). Returns whether a new row was written.</summary>
    public async Task<(bool Created, object Body)> CompleteAsync(LmsCompletionRequest r, CancellationToken ct, bool fromImport = false)
    {
        // The importer checks the same permission before it runs.
        if (!fromImport) permissions.Require(TrnPermissions.CompletionsWrite);
        var errors = new Dictionary<string, string[]>();
        var reference = r.ExternalRef?.Trim() ?? "";
        if (reference.Length is < 1 or > 200) errors["externalRef"] = ["external_ref_required"];
        if (r.Score is { } s && s is < 0 or > 100) errors["score"] = ["score_invalid"];
        if (r.CompletedAt is not { } at || at > clock.UtcNow.AddMinutes(5)) errors["completedAt"] = ["completed_at_invalid"];
        if (errors.Count > 0) throw new EpmsProblemException(422, "lms_completion_invalid", errors);
        var link = await db.LmsLinks.AsNoTracking().FirstOrDefaultAsync(l => l.Id == r.LinkId, ct) ?? throw new NotFoundException("lms_link_not_found");
        var userRef = r.UserRef?.Trim() ?? "";
        UserSummary? person = Guid.TryParse(userRef, out var uid)
            ? await users.GetAsync(uid, ct)
            : userRef.Contains('@') ? (await users.FindAsync(userRef, 2, ct)).FirstOrDefault(u => string.Equals(u.Email, userRef, StringComparison.OrdinalIgnoreCase)) : null;
        if (person is null) throw new NotFoundException("user_not_found");
        var existing = await db.LmsCompletions.AsNoTracking().FirstOrDefaultAsync(x => x.LmsLinkId == link.Id && x.UserId == person.Id && x.ExternalRef == reference, ct);
        object Body(LmsCompletion x) => new { x.Id, linkId = x.LmsLinkId, userId = x.UserId, x.CompletedAt, x.Score, x.ExternalRef };
        if (existing is not null) return (false, Body(existing));
        var row = new LmsCompletion
        {
            Id = Guid.CreateVersion7(), LmsLinkId = link.Id, UserId = person.Id, CompletedAt = r.CompletedAt!.Value, Score = r.Score, ExternalRef = reference, Source = fromImport ? "import" : "api",
        };
        var created = true;
        await uow.ExecuteAsync(async c =>
        {
            // The unique key settles a race between two deliveries of the same completion.
            var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO trn.lms_completion (id, tenant_id, lms_link_id, user_id, completed_at, score, source, external_ref)
                VALUES ({row.Id}, kernel.current_tenant(), {row.LmsLinkId}, {row.UserId}, {row.CompletedAt}, {row.Score}, {row.Source}, {row.ExternalRef})
                ON CONFLICT (lms_link_id, user_id, external_ref) DO NOTHING
                """, c);
            created = inserted == 1;
            if (!created) return;
            audit.Record("trn.lms_completion.recorded", "iam.user", person.Id.ToString(), null, new { link = link.TitleEn, reference, r.Score });
            outbox.Publish(new LmsCompletionRecorded(link.Id, link.DocumentId, person.Id, row.CompletedAt, row.Score));
        }, ct);
        if (!created)
            row = await db.LmsCompletions.AsNoTracking().FirstAsync(x => x.LmsLinkId == link.Id && x.UserId == person.Id && x.ExternalRef == reference, ct);
        return (created, Body(row));
    }
}

/// <summary>Ask-the-owner answers promoted to FAQ items (M12, PRT-04).</summary>
internal sealed class FaqWriter(TrnDbContext db, IUnitOfWork uow, IVersionQueries versions) : IFaqWriter
{
    public async Task<Guid> PromoteAsync(Guid documentId, Guid? versionId, string questionEn, string? questionAr, string answerEn, string? answerAr,
        string sourceQuestionId, CancellationToken ct)
    {
        var target = versionId ?? (await versions.GetPublishedAsync(documentId, ct))?.Id ?? throw new NotFoundException("version_not_found");
        var id = Guid.CreateVersion7();
        await uow.ExecuteAsync(async c =>
        {
            var next = (await db.LearningAids.Where(a => a.VersionId == target && a.Kind == AidKinds.Faq).MaxAsync(a => (int?)a.Order, c) ?? -1) + 1;
            db.LearningAids.Add(new LearningAid
            {
                Id = id, VersionId = target, Kind = AidKinds.Faq, Order = next, QEn = questionEn, QAr = questionAr, TextEn = answerEn, TextAr = answerAr,
                Source = AidSources.PromotedQuestion, SourceRef = sourceQuestionId,
            });
            await db.SaveChangesAsync(c);
        }, ct);
        return id;
    }
}

/// <summary>AI-drafted summary or highlights from M22: one pending draft per kind, hidden from readers until accepted.</summary>
internal sealed class LearningDraftSink(TrnDbContext db, IUnitOfWork uow) : ILearningDraftSink
{
    public async Task SetDraftAsync(Guid versionId, string kind, string textEn, string? textAr, string model, CancellationToken ct)
    {
        if (kind is not (AidKinds.Summary or AidKinds.Highlights)) throw new EpmsProblemException(422, "kind_invalid");
        await uow.ExecuteAsync(async c =>
        {
            var old = await db.LearningAids.Where(a => a.VersionId == versionId && a.Kind == kind && a.Source == AidSources.Ai && a.AcceptedBy == null).ToListAsync(c);
            db.LearningAids.RemoveRange(old);
            db.LearningAids.Add(new LearningAid { Id = Guid.CreateVersion7(), VersionId = versionId, Kind = kind, TextEn = textEn, TextAr = textAr, Source = AidSources.Ai, AiModel = model });
            await db.SaveChangesAsync(c);
        }, ct);
    }
}
