using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Time;
using Epms.Modules.Cmp.Contracts;
using Epms.Modules.Cmp.Domain;
using Epms.Modules.Cmp.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Cmp.Application;

public sealed record MappingRequest(Guid? ControlId, Guid? DocumentId, string? ClauseKey, string? Coverage, string? Note, IReadOnlyList<string>? ExternalRefs);
public sealed record MappingPatch(string? Coverage, string? Note, IReadOnlyList<string>? ExternalRefs);
public sealed record MappingRow(MappingInfo Mapping, string DocumentCode, string? DocumentTitleEn, string? DocumentTitleAr, bool Orphaned, bool CanEdit);
public sealed record MappingList(IReadOnlyList<MappingRow> Items, bool CanMap);
public sealed record ClauseOption(string Key, string Number, string Text, string? SectionKey);

/// <summary>Document and clause → control mappings (CMP-04, CMP-08). Owners map only their own documents; compliance maps any.</summary>
internal sealed class MappingService(CmpDbContext db, CmpAccess access, CoverageService coverage, TagSync tags, IUnitOfWork uow, IAuditWriter audit,
    IOutbox outbox, IClock clock, IDocumentCatalogue docs, IVersionQueries versions, IClauseReader clauses) : IMappingQuery
{
    public const int MaxRefs = 10;

    private async Task<IReadOnlyList<MappingInfo>> InfosAsync(IQueryable<Mapping> q, CancellationToken ct)
    {
        var rows = await (from m in q
                          join c in db.Controls on m.ControlId equals c.Id
                          join f in db.Frameworks on c.FrameworkId equals f.Id
                          orderby f.Short, c.Sort, c.Code, m.ClauseNumber
                          select new { m, c.Code, c.TitleEn, c.TitleAr, f.Id, f.Short, f.Color, Current = f.SupersededById == null }).AsNoTracking().ToListAsync(ct);
        return rows.Where(r => r.Current).Select(r => new MappingInfo(r.m.Id, r.m.ControlId, r.Code, r.TitleEn, r.TitleAr, r.Id, r.Short, r.Color, r.m.DocumentId,
            r.m.ClauseStableKey, r.m.ClauseNumber, r.m.Coverage, r.m.MappedBy, r.m.MappedAt, r.m.AiSuggested, r.m.Note, r.m.ExternalRefs)).ToList();
    }

    public Task<IReadOnlyList<MappingInfo>> ForDocumentAsync(Guid documentId, CancellationToken ct) => InfosAsync(db.Mappings.Where(m => m.DocumentId == documentId), ct);
    public Task<IReadOnlyList<MappingInfo>> ForControlAsync(Guid controlId, CancellationToken ct) => InfosAsync(db.Mappings.Where(m => m.ControlId == controlId), ct);
    public Task<IReadOnlyList<MappingInfo>> ForClauseAsync(Guid documentId, string stableKey, CancellationToken ct) =>
        InfosAsync(db.Mappings.Where(m => m.DocumentId == documentId && m.ClauseStableKey == stableKey), ct);

    /// <summary>GET /mappings: a document's mappings (visibility of the document), flagged orphaned when the clause is gone from the given
    /// version (default: the draft, else the published version).</summary>
    public async Task<MappingList> ListAsync(Guid documentId, Guid? versionId, CancellationToken ct)
    {
        var doc = await docs.GetForUserAsync(documentId, ct) ?? throw new NotFoundException("document_not_found");
        var items = await ForDocumentAsync(doc.Id, ct);
        var keys = await ClauseKeysAsync(doc.Id, versionId, ct);
        var may = access.MayMap(doc);
        return new MappingList(items.Select(m => new MappingRow(m, doc.Code, doc.TitleEn, doc.TitleAr,
            m.ClauseStableKey is { } k && keys is not null && !keys.Contains(k), may)).ToList(), may);
    }

    /// <summary>
    /// The version the editor works on: the newest one still on its way to publication (draft, in review or approved — the editor shows
    /// these too), else the version in force. Only checking drafts made an in-review version's new clauses unmappable.
    /// </summary>
    private async Task<Guid?> CurrentVersionAsync(Guid documentId, Guid? versionId, CancellationToken ct)
    {
        return versionId ?? await WorkingVersion.ResolveAsync(versions, documentId, ct);
    }

    private async Task<HashSet<string>?> ClauseKeysAsync(Guid documentId, Guid? versionId, CancellationToken ct)
    {
        var v = await CurrentVersionAsync(documentId, versionId, ct);
        if (v is null) return null;
        var list = await clauses.GetClausesAsync(v.Value, "en", ct);
        return list.Count == 0 ? null : list.Select(c => c.StableKey).ToHashSet();
    }

    /// <summary>Clauses the mapping modal offers (the draft's, else the published version's), headings left out.</summary>
    public async Task<IReadOnlyList<ClauseOption>> ClauseOptionsAsync(Guid documentId, Guid? versionId, CancellationToken ct)
    {
        var doc = await docs.GetForUserAsync(documentId, ct) ?? throw new NotFoundException("document_not_found");
        var v = await CurrentVersionAsync(doc.Id, versionId, ct);
        if (v is null) return [];
        var lang = access.Language == "ar" && doc.Languages.Contains("ar") ? "ar" : doc.MasterLanguage;
        return (await clauses.GetClausesAsync(v.Value, lang, ct)).Where(c => !c.Heading)
            .Select(c => new ClauseOption(c.StableKey, c.Number, c.Text.Length > 160 ? c.Text[..160] + "…" : c.Text, c.SectionKey)).ToList();
    }

    public Task<MappingInfo> AddAsync(MappingRequest r, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            if (!access.CanMapAny) throw new ForbiddenException();
            if (r.ControlId is not { } controlId || r.DocumentId is not { } documentId)
                throw new ValidationFailedException(new Dictionary<string, string[]> { [r.ControlId is null ? "controlId" : "documentId"] = ["required"] });
            var doc = await docs.GetForUserAsync(documentId, c) ?? throw new NotFoundException("document_not_found");
            if (!access.MayMap(doc)) throw new ForbiddenException("not_document_owner");
            var m = await CreateAsync(doc, controlId, r.ClauseKey, r.Coverage ?? CoverageLevels.Full, r.Note, r.ExternalRefs, ai: false, suggestionId: null, c);
            await AfterChangeAsync([doc.Id], c);
            return (await ForDocumentAsync(doc.Id, c)).First(x => x.Id == m.Id);
        }, ct);

    /// <summary>Validates and inserts one mapping (no coverage recompute; callers batch that).</summary>
    internal async Task<Mapping> CreateAsync(DocumentInfo doc, Guid controlId, string? clauseKey, string coverageLevel, string? note, IReadOnlyList<string>? refs,
        bool ai, Guid? suggestionId, CancellationToken ct)
    {
        if (!CoverageLevels.ValidMapping(coverageLevel)) throw new ValidationFailedException(new Dictionary<string, string[]> { ["coverage"] = ["invalid"] });
        var ctl = await (from x in db.Controls join f in db.Frameworks on x.FrameworkId equals f.Id
                         where x.Id == controlId && f.SupersededById == null select x).FirstOrDefaultAsync(ct) ?? throw new NotFoundException("control_not_found");
        if (ctl.Status != ControlStatuses.Active) throw new EpmsProblemException(422, "control_removed");
        string? number = null;
        var key = string.IsNullOrWhiteSpace(clauseKey) ? null : clauseKey.Trim();
        if (key is not null)
        {
            var v = await CurrentVersionAsync(doc.Id, null, ct);
            var clause = v is null ? null : await clauses.GetClauseAsync(v.Value, key, doc.MasterLanguage, ct);
            if (clause is null) throw new EpmsProblemException(422, "clause_not_found");
            number = clause.Number;
        }
        if (await db.Mappings.AnyAsync(x => x.ControlId == ctl.Id && x.DocumentId == doc.Id && x.ClauseStableKey == key, ct)) throw new ConflictException("mapping_exists");
        var m = new Mapping
        {
            Id = Guid.CreateVersion7(), ControlId = ctl.Id, DocumentId = doc.Id, ClauseStableKey = key, ClauseNumber = number, Coverage = coverageLevel,
            MappedBy = access.Me, MappedAt = clock.UtcNow, AiSuggested = ai, SuggestionId = suggestionId, Note = Texts.Clean(note, 1000), ExternalRefs = Refs(refs),
        };
        db.Mappings.Add(m);
        if (!ai)
        {
            // A human mapped exactly what the AI proposed: the open suggestion is settled by it rather than left to accept again.
            foreach (var same in await db.Suggestions.Where(x => x.Status == SuggestionStatuses.New && x.DocumentId == doc.Id && x.ControlId == ctl.Id
                         && x.ClauseStableKey == key).ToListAsync(ct))
            {
                same.Status = SuggestionStatuses.Accepted; same.DecidedBy = access.Me; same.DecidedAt = clock.UtcNow; same.MappingId = m.Id;
            }
        }
        await db.SaveChangesAsync(ct);
        audit.Record("mapping.added", "mapping", m.Id.ToString(), null,
            new { control = ctl.Code, document = doc.Code, clause = number, m.Coverage, m.AiSuggested, m.ExternalRefs });
        outbox.Publish(new MappingAdded(m.Id, ctl.Id, ctl.Code, doc.Id, key, m.Coverage, ai));
        return m;
    }

    /// <summary>CMP-08: external GRC risk ids or https links, stored verbatim (trimmed), at most ten, each up to 300 characters.</summary>
    internal static string[] Refs(IReadOnlyList<string>? refs)
    {
        if (refs is null) return [];
        var list = refs.Select(r => r?.Trim()).Where(r => !string.IsNullOrEmpty(r)).Select(r => r!).Distinct().ToList();
        var errors = new List<string>();
        if (list.Count > MaxRefs) errors.Add("too_many");
        foreach (var r in list)
        {
            if (r.Length > 300) errors.Add("too_long");
            if (r.Contains("://", StringComparison.Ordinal) || r.StartsWith("//", StringComparison.Ordinal))
            {
                if (!Uri.TryCreate(r, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps) errors.Add("https_only");
            }
            else if (r.Any(char.IsWhiteSpace) || r.Length > 60) errors.Add("invalid");
        }
        if (errors.Count > 0) throw new ValidationFailedException(new Dictionary<string, string[]> { ["externalRefs"] = [.. errors.Distinct()] });
        return [.. list];
    }

    public Task<MappingInfo> PatchAsync(Guid id, MappingPatch r, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            var m = await db.Mappings.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("mapping_not_found");
            var doc = await docs.GetForUserAsync(m.DocumentId, c) ?? throw new NotFoundException("mapping_not_found");
            if (!access.MayMap(doc)) throw new ForbiddenException("not_document_owner");
            var before = new { m.Coverage, m.Note, m.ExternalRefs };
            if (r.Coverage is not null) m.Coverage = CoverageLevels.ValidMapping(r.Coverage) ? r.Coverage
                : throw new ValidationFailedException(new Dictionary<string, string[]> { ["coverage"] = ["invalid"] });
            if (r.Note is not null) m.Note = Texts.Clean(r.Note, 1000);
            if (r.ExternalRefs is not null) m.ExternalRefs = Refs(r.ExternalRefs);
            await db.SaveChangesAsync(c);
            audit.Record("mapping.updated", "mapping", m.Id.ToString(), before, new { m.Coverage, m.Note, m.ExternalRefs });
            await AfterChangeAsync([m.DocumentId], c);
            return (await ForDocumentAsync(m.DocumentId, c)).First(x => x.Id == m.Id);
        }, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            var m = await db.Mappings.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("mapping_not_found");
            var doc = await docs.GetForUserAsync(m.DocumentId, c) ?? throw new NotFoundException("mapping_not_found");
            if (!access.MayMap(doc)) throw new ForbiddenException("not_document_owner");
            var code = await db.Controls.Where(x => x.Id == m.ControlId).Select(x => x.Code).FirstAsync(c);
            db.Mappings.Remove(m);
            await db.SaveChangesAsync(c);
            audit.Record("mapping.removed", "mapping", m.Id.ToString(), new { control = code, document = doc.Code, clause = m.ClauseNumber, m.Coverage }, null);
            outbox.Publish(new MappingRemoved(m.Id, m.ControlId, code, m.DocumentId, m.ClauseStableKey));
            await AfterChangeAsync([m.DocumentId], c);
        }, ct);

    internal async Task AfterChangeAsync(IReadOnlyCollection<Guid> documentIds, CancellationToken ct)
    {
        await tags.SyncAsync(documentIds, ct);
        await coverage.RecomputeAsync(ct);
    }

    /// <summary>M08 approval context ("CSC-1-4 · Partial → Full"): today's level of each control mapped to the document, against the level it
    /// reaches once the document's pending version is published. For a published document only mappings made after that publication count.</summary>
    public async Task<IReadOnlyList<MappingImpact>> ImpactAsync(Guid documentId, CancellationToken ct)
    {
        var model = await coverage.ModelAsync(ct);
        var mine = await db.Mappings.AsNoTracking().Where(m => m.DocumentId == documentId).ToListAsync(ct);
        if (mine.Count == 0) return [];
        var publishedAt = model.Published.Contains(documentId) ? (await versions.GetPublishedAsync(documentId, ct))?.PublishedAt : null;
        var result = new List<MappingImpact>();
        foreach (var g in mine.GroupBy(m => m.ControlId))
        {
            var ctl = model.Controls.FirstOrDefault(c => c.Id == g.Key);
            if (ctl is null || ctl.Status != ControlStatuses.Active) continue;
            var now = model.Level(ctl.Id);
            string from, to;
            if (publishedAt is { } at)
            {
                // Already published: "from" leaves out this document's newer mappings (they only count once the draft is published).
                var older = g.Where(m => m.MappedAt <= at).ToList();
                var newer = g.Where(m => m.MappedAt > at).ToList();
                if (newer.Count == 0) continue;
                from = now.ViaEquivalence ? now.Level : Best(OthersLevel(ctl.Id, documentId, model), older.Select(m => m.Coverage));
                to = Best(from, newer.Select(m => m.Coverage));
            }
            else
            {
                from = now.Level;
                to = Best(from, g.Select(m => m.Coverage));
            }
            if (from != to) result.Add(new MappingImpact(ctl.Code, model.Frameworks.First(f => f.Id == ctl.FrameworkId).Short, from, to));
        }
        return result.OrderBy(r => r.FrameworkShort).ThenBy(r => r.ControlCode).ToList();
    }

    private string OthersLevel(Guid controlId, Guid excludeDocument, CoverageModel model)
    {
        var others = db.Mappings.AsNoTracking().Where(m => m.ControlId == controlId && m.DocumentId != excludeDocument).Select(m => new { m.DocumentId, m.Coverage }).ToList();
        return Best(CoverageLevels.None, others.Where(o => model.Published.Contains(o.DocumentId)).Select(o => o.Coverage));
    }

    private static string Best(string start, IEnumerable<string> levels)
    {
        var best = start;
        foreach (var l in levels)
        {
            if (l == CoverageLevels.Full) return CoverageLevels.Full;
            if (l == CoverageLevels.Partial && best == CoverageLevels.None) best = CoverageLevels.Partial;
        }
        return best;
    }
}
