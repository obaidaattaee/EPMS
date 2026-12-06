using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Time;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Versions.Domain;
using Epms.Modules.Versions.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Epms.Modules.Versions.Application;

/// <summary>
/// Compare (VER-03), clause reads and the published content other modules read and index. Frozen pairs are cached in ver.diff_cache:
/// both sides are immutable, so the result never goes stale.
/// </summary>
internal sealed class VersionDiffService(VerDbContext db, IVersionContentSource content, ILegacyContentProvider legacy, IUnitOfWork uow, IClock clock)
    : IVersionDiff, IClauseReader, IPublishedContentProvider
{
    internal const string ClauseMode = "clauses", DocumentMode = "document";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<VersionComparison> CompareAsync(Guid aVersionId, Guid bVersionId, string language, CancellationToken ct)
    {
        language = language == "ar" ? "ar" : "en";
        var a = await db.Versions.AsNoTracking().FirstOrDefaultAsync(v => v.Id == aVersionId, ct) ?? throw new NotFoundException("version_not_found");
        var b = await db.Versions.AsNoTracking().FirstOrDefaultAsync(v => v.Id == bVersionId, ct) ?? throw new NotFoundException("version_not_found");
        if (a.DocumentId != b.DocumentId) throw new EpmsProblemException(422, "different_documents");
        var cacheable = VersionStatuses.IsFrozen(a.Status) && VersionStatuses.IsFrozen(b.Status);
        if (cacheable && await db.DiffCache.AsNoTracking().FirstOrDefaultAsync(x => x.AId == a.Id && x.BId == b.Id && x.Language == language, ct) is { } hit)
            return JsonSerializer.Deserialize<VersionComparison>(hit.Payload, Json)!;

        var result = await BuildAsync(a, b, language, ct);
        if (cacheable)
        {
            try
            {
                await uow.ExecuteAsync(_ =>
                {
                    db.DiffCache.Add(new DiffCacheEntry { AId = a.Id, BId = b.Id, Language = language, Payload = JsonSerializer.Serialize(result, Json), CreatedAt = clock.UtcNow });
                    return Task.CompletedTask;
                }, ct);
            }
            catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }) { /* a parallel request cached it */ }
            finally { db.ChangeTracker.Clear(); }
        }
        return result;
    }

    public async Task<DiffSummary> SummaryAsync(Guid aVersionId, Guid bVersionId, string language, CancellationToken ct) =>
        (await CompareAsync(aVersionId, bVersionId, language, ct)).Summary;

    private async Task<VersionComparison> BuildAsync(DocumentVersion a, DocumentVersion b, string language, CancellationToken ct)
    {
        var clausesA = await ClausesOfAsync(a, language, ct);
        var clausesB = await ClausesOfAsync(b, language, ct);
        if (clausesA.Count == 0 && clausesB.Count == 0)
        {
            // Uploaded-source documents have no clauses: compare the extracted text as one block (VER-03 document mode).
            var textA = await SourceTextAsync(a.Id, language, ct);
            var textB = await SourceTextAsync(b.Id, language, ct);
            var tokens = WordDiff.Diff(textA, textB);
            var changed = tokens.Any(t => t.Op != WordDiff.Eq);
            return new VersionComparison(a.Id, b.Id, language, DocumentMode, [], new DiffSummary(0, 0, changed ? 1 : 0, 0, changed ? 0 : 1, []),
                textA, textB, tokens);
        }
        var (clauses, summary) = ClauseAligner.Compare(clausesA, clausesB);
        return new VersionComparison(a.Id, b.Id, language, ClauseMode, clauses, summary);
    }

    private async Task<string> SourceTextAsync(Guid versionId, string language, CancellationToken ct)
    {
        var texts = await content.GetSourceTextsAsync(versionId, ct);
        return (texts.FirstOrDefault(t => t.Name == $"source.{language}") ?? texts.FirstOrDefault())?.Text ?? "";
    }

    /// <summary>Editor content of the version; a version recorded for imported content falls back to the text Lib keeps.</summary>
    private async Task<IReadOnlyList<VersionClause>> ClausesOfAsync(DocumentVersion v, string language, CancellationToken ct)
    {
        var list = await content.GetClausesAsync(v.Id, language, ct);
        if (list.Count > 0 || v.Status is not (VersionStatuses.Published or VersionStatuses.Retired or VersionStatuses.Archived)) return list;
        var old = await legacy.GetAsync(v.DocumentId, ct);
        return old is null ? [] : [.. old.Clauses.Select((c, i) => new VersionClause(c.StableKey, c.Number,
            (language == "ar" ? c.TextAr ?? c.TextEn : c.TextEn ?? c.TextAr) ?? "", c.Heading, null, i))];
    }

    public async Task<IReadOnlyList<VersionClause>> GetClausesAsync(Guid versionId, string language, CancellationToken ct)
    {
        var v = await db.Versions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == versionId, ct) ?? throw new NotFoundException("version_not_found");
        return await ClausesOfAsync(v, language, ct);
    }

    public async Task<VersionClause?> GetClauseAsync(Guid versionId, string stableKey, string language, CancellationToken ct) =>
        (await GetClausesAsync(versionId, language, ct)).FirstOrDefault(c => c.StableKey == stableKey);

    // ── IPublishedContentProvider: the version in force (or the retired one), bilingual by stable key ───────────────────

    public async Task<PublishedContent?> GetAsync(Guid documentId, CancellationToken ct)
    {
        var versions = await db.Versions.AsNoTracking()
            .Where(v => v.DocumentId == documentId && (v.Status == VersionStatuses.Published || v.Status == VersionStatuses.Retired || v.Status == VersionStatuses.Archived))
            .ToListAsync(ct);
        var v = versions.FirstOrDefault(x => x.Status == VersionStatuses.Published)
            ?? versions.Where(x => x.Status != VersionStatuses.Published).OrderByDescending(x => x.Major).ThenByDescending(x => x.Minor).FirstOrDefault();
        var old = await legacy.GetAsync(documentId, ct);
        // Documents brought in without a version record (bulk import before M05) keep reading their imported text.
        if (v is null) return old;
        var languages = await content.GetLanguagesAsync(v.Id, ct);
        var sources = await content.GetSourceTextsAsync(v.Id, ct);
        var legacyAttachments = old?.Attachments ?? [];
        if (languages.Count == 0)
            return old is null && sources.Count == 0 ? null
                : new PublishedContent(documentId, v.Label, old?.Clauses ?? [], [.. sources, .. legacyAttachments]);
        // languages[0] is the master: its clause order wins; the other language joins by stable key.
        var byLang = new Dictionary<string, IReadOnlyList<VersionClause>>();
        foreach (var l in languages) byLang[l] = await content.GetClausesAsync(v.Id, l, ct);
        var en = byLang.GetValueOrDefault("en")?.ToDictionary(c => c.StableKey, c => c.Text) ?? [];
        var ar = byLang.GetValueOrDefault("ar")?.ToDictionary(c => c.StableKey, c => c.Text) ?? [];
        var clauses = byLang[languages[0]].Select(c => new PublishedClause(c.StableKey, c.Number, c.Heading,
            en.GetValueOrDefault(c.StableKey), ar.GetValueOrDefault(c.StableKey))).ToList();
        return new PublishedContent(documentId, v.Label, clauses, [.. sources, .. legacyAttachments]);
    }
}
