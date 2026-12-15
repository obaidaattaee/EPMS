using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Time;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Authoring.Domain;
using Epms.Modules.Authoring.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Authoring.Application;

/// <summary>Draft content for other modules (docs/14: M05 freeze and diff, M06 translation, M09 publishing). Reads trust the caller.</summary>
internal sealed class ContentStore(AutDbContext db, IUnitOfWork uow, IVersionQueries versions, TemplateService templates, IDocumentCatalogue docs, IClock clock)
    : IContentStore, IContentCommands
{
    public async Task<VariantInfo?> GetVariantAsync(Guid versionId, string lang, CancellationToken ct)
    {
        var v = await db.Variants.AsNoTracking().FirstOrDefaultAsync(x => x.VersionId == versionId && x.Language == lang, ct);
        return v is null ? null : Info(v);
    }

    public async Task<IReadOnlyList<ClauseInfo>> GetClausesAsync(Guid versionId, string lang, CancellationToken ct)
    {
        var v = await db.Variants.AsNoTracking().FirstOrDefaultAsync(x => x.VersionId == versionId && x.Language == lang, ct);
        if (v is null) return [];
        return await db.Clauses.AsNoTracking().Where(c => c.VariantId == v.Id).OrderBy(c => c.Order)
            .Select(c => new ClauseInfo(c.StableKey, c.Number, c.IsHeading, c.SectionKey, c.TextPlain, c.Html, c.AiSuggested)).ToListAsync(ct);
    }

    public async Task<JsonObject?> GetCanonicalJsonAsync(Guid versionId, string lang, CancellationToken ct)
    {
        var v = await db.Variants.AsNoTracking().FirstOrDefaultAsync(x => x.VersionId == versionId && x.Language == lang, ct);
        return v is null ? null : ContentModel.WithoutComments(JsonNode.Parse(v.ContentJson)!.AsObject());
    }

    public async Task<VariantInfo> CreateVariantAsync(Guid versionId, string lang, VariantStart start, Guid? cloneOfVersionId, CancellationToken ct)
    {
        if (lang is not ("en" or "ar")) throw new ValidationFailedException(new Dictionary<string, string[]> { ["lang"] = ["unknown"] });
        var ver = await versions.GetAsync(versionId, ct) ?? throw new NotFoundException();
        if (await db.Variants.AnyAsync(x => x.VersionId == versionId && x.Language == lang, ct)) throw new ConflictException("variant_exists");
        var d = await docs.GetAsync(ver.DocumentId, ct) ?? throw new NotFoundException("document_not_found");
        JsonObject content;
        Guid? templateId = null;
        switch (start)
        {
            case VariantStart.Clone:
                var from = await db.Variants.AsNoTracking().Where(x => x.VersionId == (cloneOfVersionId ?? versionId))
                    .OrderByDescending(x => x.IsMaster).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("no_variant");
                // A translation keeps the stable keys of its master (alignment, M06).
                content = ContentModel.WithoutComments(JsonNode.Parse(from.ContentJson)!.AsObject());
                break;
            case VariantStart.Skeleton:
                var master = await db.Variants.AsNoTracking().FirstOrDefaultAsync(x => x.VersionId == versionId && x.IsMaster, ct)
                    ?? throw new NotFoundException("no_variant");
                if (master.Language == lang) throw new EpmsProblemException(422, "master_language");
                content = ContentModel.Skeleton(JsonNode.Parse(master.ContentJson)!.AsObject(), lang);
                break;
            case VariantStart.Template when await templates.GetActiveAsync(d.TypeCode, ct) is { } tpl:
                content = TemplateDocuments.Build(tpl, lang, StableKeys.New);
                templateId = tpl.Id;
                break;
            default:
                content = TemplateDocuments.Blank(lang, StableKeys.New);
                break;
        }
        var variant = new ContentVariant
        {
            Id = Guid.CreateVersion7(), DocumentId = d.Id, VersionId = versionId, Language = lang, IsMaster = false, TemplateId = templateId,
            ContentJson = content.ToJsonString(), ContentHash = Projection.Hash(content), SavedAt = clock.UtcNow,
        };
        await uow.ExecuteAsync(async c =>
        {
            db.Variants.Add(variant);
            await Projection.ApplyAsync(db, variant, content, c);
        }, ct);
        return Info(variant);
    }

    public async Task CopyForNewVersionAsync(Guid fromVersionId, Guid toVersionId, CancellationToken ct)
    {
        var to = await versions.GetAsync(toVersionId, ct) ?? throw new NotFoundException();
        await ContentCopy.CopyAsync(db, uow, clock, fromVersionId, toVersionId, to.DocumentId, ct);
    }

    internal static VariantInfo Info(ContentVariant v) => new(v.Id, v.DocumentId, v.VersionId, v.Language, v.IsMaster, v.SourceMode, v.SourceFileId,
        v.WordCount, v.ClauseCount, v.SavedAt, v.Etag);
}

/// <summary>Never-published drafts in search (Lib extension point): the draft clauses and the extracted text of an uploaded source.</summary>
internal sealed class DraftContentProvider(AutDbContext db, IVersionQueries versions) : IDraftContentProvider
{
    public async Task<PublishedContent?> GetAsync(Guid documentId, CancellationToken ct)
    {
        var draft = await versions.GetDraftAsync(documentId, ct);
        if (draft is null) return null;
        var variants = await db.Variants.AsNoTracking().Where(v => v.VersionId == draft.Id).ToListAsync(ct);
        if (variants.Count == 0) return null;
        var master = variants.FirstOrDefault(v => v.IsMaster) ?? variants[0];
        var masterRows = await db.Clauses.AsNoTracking().Where(c => c.VariantId == master.Id).OrderBy(c => c.Order).ToListAsync(ct);
        var other = variants.FirstOrDefault(v => v.Id != master.Id);
        var otherText = other is null ? new Dictionary<string, string>()
            : await db.Clauses.AsNoTracking().Where(c => c.VariantId == other.Id).ToDictionaryAsync(c => c.StableKey, c => c.TextPlain, ct);
        var clauses = masterRows.Select(c =>
        {
            otherText.TryGetValue(c.StableKey, out var o);
            var (textEn, textAr) = master.Language == "ar" ? (o, c.TextPlain) : (c.TextPlain, o);
            return new PublishedClause(c.StableKey, c.Number, c.IsHeading, textEn, textAr);
        }).ToList();
        var attachments = variants.Where(v => v.SourceFileId is not null && !string.IsNullOrEmpty(v.SourceText))
            .Select(v => new PublishedAttachment(v.SourceFileId!.Value, $"source.{v.Language}", v.SourceText!)).ToList();
        attachments.AddRange(await AttachmentTexts.OfVersionAsync(db, draft.Id, ct));
        return new PublishedContent(documentId, draft.ProvisionalLabel, clauses, attachments);
    }
}

/// <summary>Copies every language variant and attachment of one version into another (new version, restore), keeping stable keys.</summary>
internal static class ContentCopy
{
    public static async Task CopyAsync(AutDbContext db, IUnitOfWork uow, IClock clock, Guid fromVersionId, Guid toVersionId, Guid documentId, CancellationToken ct)
    {
        var variants = await db.Variants.AsNoTracking().Where(x => x.VersionId == fromVersionId).ToListAsync(ct);
        var attachments = await db.Attachments.AsNoTracking().Where(a => a.VersionId == fromVersionId).ToListAsync(ct);
        await uow.ExecuteAsync(async c =>
        {
            foreach (var from in variants)
            {
                if (await db.Variants.AnyAsync(x => x.VersionId == toVersionId && x.Language == from.Language, c)) continue;
                var content = ContentModel.WithoutComments(JsonNode.Parse(from.ContentJson)!.AsObject());
                var v = new ContentVariant
                {
                    Id = Guid.CreateVersion7(), DocumentId = documentId, VersionId = toVersionId, Language = from.Language, IsMaster = from.IsMaster,
                    TemplateId = from.TemplateId, SourceFileId = from.SourceFileId, SourceMode = from.SourceMode, SourceText = from.SourceText,
                    SourcePreviewFileId = from.SourcePreviewFileId, ContentJson = content.ToJsonString(), ContentHash = Projection.Hash(content), SavedAt = clock.UtcNow,
                };
                db.Variants.Add(v);
                await Projection.ApplyAsync(db, v, content, c);
            }
            foreach (var a in attachments)
                db.Attachments.Add(new Attachment
                {
                    Id = Guid.CreateVersion7(), VersionId = toVersionId, FileId = a.FileId, TitleEn = a.TitleEn, TitleAr = a.TitleAr, Kind = a.Kind,
                    Sort = a.Sort, AddedBy = a.AddedBy, AddedAt = clock.UtcNow, FileName = a.FileName, ExtractedText = a.ExtractedText,
                });
        }, ct);
    }

}
