using System.Text.Json.Nodes;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Lib.Domain;
using Epms.Modules.Lib.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Epms.Modules.Lib.Application;

/// <summary>Imported, migrated and seeded content (clause text and extracted attachment text) that Lib stores with the document.</summary>
internal sealed class LegacyContentProvider(LibDbContext db) : ILegacyContentProvider
{
    public async Task<PublishedContent?> GetAsync(Guid documentId, CancellationToken ct)
    {
        var d = await db.Documents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == documentId, ct);
        if (d is null) return null;
        var clauses = await db.SeedClauses.AsNoTracking().Where(c => c.DocumentId == documentId).OrderBy(c => c.Sort)
            .Select(c => new PublishedClause(c.StableKey, c.Number, c.Heading, c.TextEn, c.TextAr)).ToListAsync(ct);
        var attachments = await db.AttachmentTexts.AsNoTracking().Where(a => a.DocumentId == documentId).OrderBy(a => a.Name)
            .Select(a => new PublishedAttachment(a.FileId, a.Name, a.Text)).ToListAsync(ct);
        return new PublishedContent(documentId, d.CurrentVersionLabel, clauses, attachments);
    }
}

/// <summary>Builds and writes search entries (IDocumentIndexer). Search failures never fail the business write; the entry is rebuilt later.</summary>
internal sealed class LibIndexer(LibDbContext db, LibSearchIndex index, IPublishedContentProvider content, IEnumerable<IDraftContentProvider> drafts,
    ILogger<LibIndexer> log) : IDocumentIndexer
{
    public async Task ReindexAsync(Guid documentId, CancellationToken ct)
    {
        try
        {
            await EnsureAsync(ct);
            var d = await db.Documents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == documentId, ct);
            if (d is null) { await index.DeleteAsync(documentId, ct); return; }
            await index.IndexAsync(await BuildAsync(d, ct), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning(e, "Re-indexing document {DocumentId} failed; it will be rebuilt with the index", documentId);
        }
    }

    public async Task DeleteAsync(Guid documentId, CancellationToken ct)
    {
        try { await index.DeleteAsync(documentId, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning(e, "Removing {DocumentId} from search failed", documentId); }
    }

    public Task EnsureAsync(CancellationToken ct) => index.EnsureAsync(LoadAllAsync, ct);

    /// <summary>Drops and rebuilds the tenant's index from the database.</summary>
    public async Task RebuildAsync(CancellationToken ct)
    {
        await index.DropAsync(ct);
        await EnsureAsync(ct);
    }

    private async Task<IReadOnlyList<JsonObject>> LoadAllAsync(CancellationToken ct)
    {
        var docs = await db.Documents.AsNoTracking().ToListAsync(ct);
        var list = new List<JsonObject>(docs.Count);
        foreach (var d in docs) list.Add(await BuildAsync(d, ct));
        return list;
    }

    internal async Task<JsonObject> BuildAsync(Document d, CancellationToken ct)
    {
        static JsonArray Arr(IEnumerable<string> v) => new(v.Select(x => (JsonNode)x).ToArray());
        var doc = new JsonObject
        {
            ["id"] = d.Id.ToString(),
            ["code"] = d.Code,
            ["title_en"] = d.TitleEn,
            ["title_ar"] = d.TitleAr,
            ["summary_en"] = d.SummaryEn,
            ["summary_ar"] = d.SummaryAr,
            ["type"] = d.TypeCode,
            ["category"] = d.CategoryId.ToString(),
            ["department"] = d.DepartmentCode,
            ["status"] = d.Status,
            ["classification"] = d.Classification,
            ["owner_id"] = d.OwnerId.ToString(),
            ["framework_ids"] = Arr(d.FrameworkIds),
            ["control_ids"] = Arr(d.ControlIds),
            ["languages"] = Arr(d.Languages),
            ["tags"] = Arr(d.Tags),
            ["acl"] = Arr(d.Acl),
            ["reviewer_ids"] = Arr(d.ReviewerIds.Select(r => r.ToString())),
            ["attestation_required"] = d.AttestationRequired ? "true" : "false",
            ["version_label"] = d.CurrentVersionLabel,
            ["effective_date"] = d.EffectiveDate?.ToString("yyyy-MM-dd"),
            ["next_review_date"] = d.NextReviewDate?.ToString("yyyy-MM-dd"),
        };
        // Published documents: the published version only (a revision in progress never leaks to readers). Never-published drafts: the
        // draft content from M04, found only by people who may see the draft (same visibility filter).
        var published = d.Status is DocumentStatuses.Published or DocumentStatuses.UnderRevision or DocumentStatuses.Retired;
        PublishedContent? c = null;
        if (published) c = await content.GetAsync(d.Id, ct);
        else if (d.Status == DocumentStatuses.Draft)
            foreach (var p in drafts) if ((c = await p.GetAsync(d.Id, ct)) is not null) break;
        doc["clauses"] = new JsonArray((c?.Clauses ?? []).Where(x => !x.Heading).Select(x => (JsonNode)new JsonObject
        {
            ["stable_key"] = x.StableKey, ["number"] = x.Number, ["text_en"] = x.TextEn, ["text_ar"] = x.TextAr,
        }).ToArray());
        doc["attachments"] = new JsonArray((c?.Attachments ?? []).Select(x => (JsonNode)new JsonObject
        {
            ["file_id"] = x.FileId.ToString(), ["name"] = x.Name, ["text"] = x.Text,
        }).ToArray());
        return doc;
    }
}

/// <summary>Writes the framework and control tags M15 derives from mappings, then refreshes the search entry.</summary>
internal sealed class DocumentControlTags(LibDbContext db, IDocumentIndexer indexer) : Contracts.IDocumentControlTags
{
    public async Task SetAsync(Guid documentId, IReadOnlyList<string> frameworkKeys, IReadOnlyList<string> controlCodes, CancellationToken ct)
    {
        var fw = frameworkKeys.Distinct().Order(StringComparer.Ordinal).ToList();
        var ctl = controlCodes.Distinct().Order(StringComparer.Ordinal).ToList();
        var n = await db.Documents.Where(d => d.Id == documentId).ExecuteUpdateAsync(s => s.SetProperty(d => d.FrameworkIds, fw).SetProperty(d => d.ControlIds, ctl), ct);
        if (n > 0) await indexer.ReindexAsync(documentId, ct);
    }
}
