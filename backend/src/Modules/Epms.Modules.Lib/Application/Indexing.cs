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

/// <summary>
/// Builds and writes search entries (IDocumentIndexer). Search is optional: a failure never fails the business write. The
/// document is queued in lib.search_backlog and re-indexed by <see cref="LibSearchCatchUpJob"/> once search is back.
/// </summary>
internal sealed class LibIndexer(LibDbContext db, LibSearchIndex index, IPublishedContentProvider content, IEnumerable<IDraftContentProvider> drafts,
    SearchCircuit circuit, Epms.Kernel.Tenancy.ITenantContext tenant, ILogger<LibIndexer> log) : IDocumentIndexer
{
    public async Task ReindexAsync(Guid documentId, CancellationToken ct)
    {
        if (circuit.IsOpen) { await QueueAsync(documentId, ct); return; }
        try { await ReindexOrThrowAsync(documentId, ct); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            circuit.Trip();
            log.LogWarning(e, "Search unavailable: document {DocumentId} queued for re-indexing", documentId);
            await QueueAsync(documentId, ct);
        }
    }

    /// <summary>Writes (or removes) one document's entry; throws when search is unreachable.</summary>
    internal async Task ReindexOrThrowAsync(Guid documentId, CancellationToken ct)
    {
        await EnsureAsync(ct);
        var d = await db.Documents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == documentId, ct);
        if (d is null) { await index.DeleteAsync(documentId, ct); return; }
        await index.IndexAsync(await BuildAsync(d, ct), ct);
    }

    public async Task DeleteAsync(Guid documentId, CancellationToken ct)
    {
        if (circuit.IsOpen) { await QueueAsync(documentId, ct); return; }
        try { await index.DeleteAsync(documentId, ct); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            circuit.Trip();
            log.LogWarning(e, "Search unavailable: removal of {DocumentId} queued", documentId);
            await QueueAsync(documentId, ct); // re-indexing a deleted document removes its entry
        }
    }

    /// <summary>Raw insert, so it never flushes the caller's tracked changes.</summary>
    private async Task QueueAsync(Guid documentId, CancellationToken ct) =>
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO lib.search_backlog (tenant_id, document_id) VALUES ({tenant.TenantId}, {documentId}) ON CONFLICT DO NOTHING", ct);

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

/// <summary>
/// After a search failure, skip search for a short while (per process) so requests fall back at once instead of each waiting
/// for the client timeout, and writes go straight to the backlog.
/// </summary>
internal sealed class SearchCircuit(Epms.Kernel.Time.IClock clock)
{
    internal static readonly TimeSpan OpenFor = TimeSpan.FromSeconds(30);
    private long _openUntilTicks;

    public bool IsOpen => clock.UtcNow.UtcTicks < Interlocked.Read(ref _openUntilTicks);
    public void Trip() => Interlocked.Exchange(ref _openUntilTicks, (clock.UtcNow + OpenFor).UtcTicks);
    public void Reset() => Interlocked.Exchange(ref _openUntilTicks, 0);
}

/// <summary>
/// Every 5 minutes per tenant: when search is reachable, re-index the documents queued while it wasn't; when the tenant's
/// index is gone (search reset), rebuild it from the database. Does nothing while search is down.
/// </summary>
internal sealed class LibSearchCatchUpJob(LibDbContext db, LibSearchIndex index, LibIndexer indexer, SearchCircuit circuit,
    ILogger<LibSearchCatchUpJob> log) : Epms.Kernel.Events.ITenantJob
{
    public async Task RunAsync(Epms.Kernel.Events.TenantJobContext context, CancellationToken ct)
    {
        var probe = await index.ProbeAsync(ct);
        if (probe == LibSearchIndex.Probe.Down) return;
        circuit.Reset();
        if (probe == LibSearchIndex.Probe.Missing)
        {
            await indexer.EnsureAsync(ct); // recreated and filled from the database
            await db.Database.ExecuteSqlRawAsync("DELETE FROM lib.search_backlog", ct);
            log.LogInformation("Library index was missing and has been rebuilt");
            return;
        }
        var done = 0;
        while (true)
        {
            var batch = await db.Database.SqlQueryRaw<Guid>("SELECT document_id AS \"Value\" FROM lib.search_backlog ORDER BY queued_at LIMIT 200").ToListAsync(ct);
            if (batch.Count == 0) break;
            foreach (var id in batch)
            {
                try { await indexer.ReindexOrThrowAsync(id, ct); }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    circuit.Trip();
                    log.LogWarning(e, "Search dropped again during catch-up; {Done} re-indexed, the rest waits for the next run", done);
                    return;
                }
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM lib.search_backlog WHERE document_id = {id}", ct);
                done++;
            }
        }
        if (done > 0) log.LogInformation("Search caught up: {Count} queued documents re-indexed", done);
    }
}
