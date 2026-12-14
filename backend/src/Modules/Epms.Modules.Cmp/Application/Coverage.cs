using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Time;
using Epms.Modules.Att.Contracts;
using Epms.Modules.Cmp.Contracts;
using Epms.Modules.Cmp.Domain;
using Epms.Modules.Cmp.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Rev.Contracts;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Cmp.Application;

public sealed record EquivalenceRequest(Guid? ControlA, Guid? ControlB, string? BasisEn, string? BasisAr);
public sealed record EquivalenceSide(Guid ControlId, string Code, string? TitleEn, string? TitleAr, Guid FrameworkId, string FrameworkShort);
public sealed record EquivalenceRow(Guid Id, EquivalenceSide A, EquivalenceSide B, string? BasisEn, string? BasisAr);
public sealed record EquivalenceList(IReadOnlyList<EquivalenceRow> Items, IReadOnlyList<FrameworkColumn> Frameworks, bool CanManage, bool CountsAsCoverage);
public sealed record FrameworkColumn(Guid Id, string Short, string Color);
public sealed record CoverageSummary(int Gaps, int Equivalences, int NewSuggestions, bool AiEnabled, bool CanMap);

public sealed record SuggestionRow(Guid Id, Guid DocumentId, string DocumentCode, string? DocumentTitleEn, string? DocumentTitleAr, string? ClauseNumber,
    string? ExcerptEn, string? ExcerptAr, Guid ControlId, string ControlCode, string? ControlTitleEn, string? ControlTitleAr, string FrameworkShort,
    decimal Confidence, string Model, string Status, bool CanDecide);
public sealed record BulkAcceptResult(int Accepted, IReadOnlyList<Guid> Skipped);

public sealed record ControlDocumentRow(Guid MappingId, Guid DocumentId, string Code, string? TitleEn, string? TitleAr, string? Version, string Status,
    DateOnly? ApprovedOn, DateOnly? NextReview, int? AttestationPct, string Coverage, string? ClauseNumber, bool AiSuggested, IReadOnlyList<string> ExternalRefs,
    bool CanEdit);
public sealed record ControlPage(ControlInfo Control, string FrameworkName, string? FrameworkNameAr, string FrameworkColor, bool FrameworkActive, string? DomainNameEn,
    string? DomainNameAr, bool Pending, IReadOnlyList<ControlDocumentRow> Documents, IReadOnlyList<EquivalenceSide> Equivalents, bool CanExport, bool CanMap,
    bool CanManage);

/// <summary>Coverage reads (CMP-06), equivalences (CMP-05), the control page and evidence (CMP-09) and the AI suggestion inbox (AI-07).</summary>
internal sealed class CoverageReads(CmpDbContext db, CmpAccess access, CoverageService coverage, MappingService mappings, IUnitOfWork uow, IAuditWriter audit,
    IClock clock, IDocumentCatalogue docs, IVersionQueries versions, IReviewQuery reviews, IAttestationReader attestations)
    : ICoverageQuery, IControlEvidenceProvider, IMappingSuggestionSink
{
    // ── coverage ────────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<FrameworkInfo?> FrameworkAsync(Guid frameworkId, CancellationToken ct)
    {
        var m = await coverage.ModelAsync(ct);
        return m.Frameworks.FirstOrDefault(f => f.Id == frameworkId) is { } f ? FrameworkService.Info(f, m) : null;
    }

    public async Task<IReadOnlyList<HeatRow>> HeatmapAsync(CancellationToken ct)
    {
        var m = await coverage.ModelAsync(ct);
        return m.Frameworks.Where(f => f.Active).Select(f =>
        {
            var fc = m.ByFramework[f.Id];
            var cells = m.Domains.Where(d => d.FrameworkId == f.Id).Select(d =>
            {
                var dc = fc.Domains.First(x => x.DomainId == d.Id);
                return new HeatCell(d.Id, d.NameEn, d.NameAr, dc.Controls, dc.Mapped, CoverageCalculator.Pct(dc.Mapped, dc.Controls));
            }).Where(c => c.Controls > 0).ToList();
            return new HeatRow(f.Id, f.Short, f.NameEn, f.NameAr, f.Color, fc.Pct, cells);
        }).ToList();
    }

    public async Task<CoverageGaps> GapsAsync(CancellationToken ct)
    {
        var m = await coverage.ModelAsync(ct);
        var active = m.Frameworks.Where(f => f.Active).ToDictionary(f => f.Id);
        var controls = m.Controls.Where(c => active.ContainsKey(c.FrameworkId) && c.Status == ControlStatuses.Active && !m.Level(c.Id).Covered)
            .Select(c => new GapControl(c.Id, c.Code, c.TitleEn, c.TitleAr, c.FrameworkId, active[c.FrameworkId].Short)).ToList();
        var mapped = (await db.Mappings.AsNoTracking().Select(x => x.DocumentId).Distinct().ToListAsync(ct)).ToHashSet();
        var published = await docs.ListBriefsAsync([DocumentStatuses.Published, DocumentStatuses.UnderRevision], null, ct);
        var documents = published.Where(d => !mapped.Contains(d.Id)).OrderBy(d => d.Code)
            .Select(d => new GapDocument(d.Id, d.Code, d.TitleEn, d.TitleAr)).ToList();
        return new CoverageGaps(controls, documents);
    }

    public async Task<IReadOnlyList<TrendPoint>> TrendAsync(Guid? frameworkId, int days, CancellationToken ct)
    {
        var m = await coverage.ModelAsync(ct);
        var ids = frameworkId is { } id ? [id] : m.Frameworks.Where(f => f.Active).Select(f => f.Id).ToList();
        var since = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime).AddDays(-Math.Clamp(days, 1, 3660));
        var snaps = await db.Snapshots.AsNoTracking().Where(s => ids.Contains(s.FrameworkId) && s.Date >= since).ToListAsync(ct);
        return snaps.GroupBy(s => s.Date).OrderBy(g => g.Key)
            .Select(g => new TrendPoint(g.Key, CoverageCalculator.Pct(g.Sum(s => s.Mapped), g.Sum(s => s.Controls)))).ToList();
    }

    public async Task<CoverageSummary> SummaryAsync(CancellationToken ct)
    {
        access.RequireCoverage();
        var gaps = await GapsAsync(ct);
        var ai = await AiOnAsync(ct);
        var eq = await db.Equivalences.CountAsync(ct);
        var sugg = ai ? await db.Suggestions.CountAsync(s => s.Status == SuggestionStatuses.New, ct) : 0;
        return new CoverageSummary(gaps.Controls.Count, eq, sugg, ai, access.CanMapAny);
    }

    private async Task<bool> AiOnAsync(CancellationToken ct)
    {
        try { await access.RequireAiAsync(ct); return true; }
        catch (EpmsProblemException) { return false; }
    }

    /// <summary>Daily snapshot of every current framework (the cmp.coverage-snapshot job; idempotent per day).</summary>
    public async Task<int> SnapshotAsync(DateOnly date, CancellationToken ct)
    {
        coverage.Forget();
        var m = await coverage.ModelAsync(ct);
        var n = 0;
        foreach (var f in m.Frameworks)
        {
            var fc = m.ByFramework[f.Id];
            var byDomain = JsonSerializer.Serialize(fc.Domains.Select(d => new { domainId = d.DomainId, c = d.Controls, m = d.Mapped }), JsonSerializerOptions.Web);
            var row = await db.Snapshots.FirstOrDefaultAsync(s => s.FrameworkId == f.Id && s.Date == date, ct);
            if (row is null) db.Snapshots.Add(row = new CoverageSnapshot { FrameworkId = f.Id, Date = date });
            row.Controls = fc.Controls; row.Mapped = fc.Mapped; row.Full = fc.Full; row.Partial = fc.Partial; row.ByDomain = byDomain;
            n++;
        }
        await db.SaveChangesAsync(ct);
        return n;
    }

    // ── equivalences ────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<EquivalenceList> EquivalencesAsync(CancellationToken ct)
    {
        access.RequireCoverage();
        var m = await coverage.ModelAsync(ct);
        var byId = m.Controls.ToDictionary(c => c.Id);
        var fws = m.Frameworks.ToDictionary(f => f.Id);
        EquivalenceSide Side(Control c) => new(c.Id, c.Code, c.TitleEn, c.TitleAr, c.FrameworkId, fws[c.FrameworkId].Short);
        var rows = (await db.Equivalences.AsNoTracking().OrderBy(e => e.CreatedAt).ThenBy(e => e.Id).ToListAsync(ct))
            .Where(e => byId.ContainsKey(e.ControlA) && byId.ContainsKey(e.ControlB))
            .Select(e => new EquivalenceRow(e.Id, Side(byId[e.ControlA]), Side(byId[e.ControlB]), e.BasisEn, e.BasisAr)).ToList();
        var cols = m.Frameworks.Where(f => f.Active).Select(f => new FrameworkColumn(f.Id, f.Short, f.Color)).ToList();
        var counts = (await db.Settings.AsNoTracking().FirstOrDefaultAsync(ct))?.CountEquivalenceAsCoverage ?? true;
        return new EquivalenceList(rows, cols, access.CanManageFrameworks, counts);
    }

    public Task<EquivalenceRow> AddEquivalenceAsync(EquivalenceRequest r, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            access.RequireManage();
            if (r.ControlA is not { } a || r.ControlB is not { } b) throw new ValidationFailedException(new Dictionary<string, string[]> { ["controlB"] = ["required"] });
            if (a == b) throw new EpmsProblemException(400, "equivalence_self");
            var m = await coverage.ModelAsync(c);
            var ca = m.Controls.FirstOrDefault(x => x.Id == a) ?? throw new NotFoundException("control_not_found");
            var cb = m.Controls.FirstOrDefault(x => x.Id == b) ?? throw new NotFoundException("control_not_found");
            if (ca.FrameworkId == cb.FrameworkId) throw new EpmsProblemException(400, "equivalence_same_framework");
            if (await db.Equivalences.AnyAsync(e => (e.ControlA == a && e.ControlB == b) || (e.ControlA == b && e.ControlB == a), c))
                throw new ConflictException("equivalence_exists");
            var e = new Equivalence
            {
                Id = Guid.CreateVersion7(), ControlA = a, ControlB = b, BasisEn = Texts.Clean(r.BasisEn, 300), BasisAr = Texts.Clean(r.BasisAr, 300),
                CreatedBy = access.Me, CreatedAt = clock.UtcNow,
            };
            db.Equivalences.Add(e);
            await db.SaveChangesAsync(c);
            audit.Record("equivalence.added", "equivalence", e.Id.ToString(), null, new { a = ca.Code, b = cb.Code, e.BasisEn, e.BasisAr });
            await coverage.RecomputeAsync(c);
            return (await EquivalencesAsync(c)).Items.First(x => x.Id == e.Id);
        }, ct);

    public Task RemoveEquivalenceAsync(Guid id, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            access.RequireManage();
            var e = await db.Equivalences.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("equivalence_not_found");
            db.Equivalences.Remove(e);
            await db.SaveChangesAsync(c);
            audit.Record("equivalence.removed", "equivalence", e.Id.ToString(), new { e.ControlA, e.ControlB }, null);
            await coverage.RecomputeAsync(c);
        }, ct);

    // ── control page and evidence ───────────────────────────────────────────────────────────────────────────────

    public async Task<ControlPage> ControlPageAsync(string idOrCode, CancellationToken ct)
    {
        var m = await coverage.ModelAsync(ct);
        var ctl = (Guid.TryParse(idOrCode, out var gid) ? m.Controls.FirstOrDefault(c => c.Id == gid) : null)
            ?? m.Controls.Where(c => string.Equals(c.Code, idOrCode, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => m.Frameworks.First(f => f.Id == c.FrameworkId).Active).FirstOrDefault()
            ?? throw new NotFoundException("control_not_found");
        // Compliance and auditors see every control; others only those mapped to a document they may map.
        var rows = await DocumentRowsAsync(ctl.Id, m, ct);
        if (!access.CanSeeCoverage && !rows.Any(r => r.CanEdit)) throw new NotFoundException("control_not_found");
        var fw = m.Frameworks.First(f => f.Id == ctl.FrameworkId);
        var dom = m.Domains.FirstOrDefault(d => d.Id == ctl.DomainId);
        var fws = m.Frameworks.ToDictionary(f => f.Id);
        var eqIds = await db.Equivalences.AsNoTracking().Where(e => e.ControlA == ctl.Id || e.ControlB == ctl.Id)
            .Select(e => e.ControlA == ctl.Id ? e.ControlB : e.ControlA).ToListAsync(ct);
        var eqs = m.Controls.Where(c => eqIds.Contains(c.Id)).Select(c => new EquivalenceSide(c.Id, c.Code, c.TitleEn, c.TitleAr, c.FrameworkId, fws[c.FrameworkId].Short)).ToList();
        return new ControlPage(FrameworkService.ControlInfoOf(ctl, m), fw.NameEn ?? fw.Short, fw.NameAr, fw.Color, fw.Active, dom?.NameEn, dom?.NameAr, m.Level(ctl.Id).Pending,
            rows, eqs, access.CanExportEvidence && access.CanSeeCoverage, access.CanMapAny, access.CanManageFrameworks);
    }

    private async Task<IReadOnlyList<ControlDocumentRow>> DocumentRowsAsync(Guid controlId, CoverageModel m, CancellationToken ct)
    {
        var maps = await db.Mappings.AsNoTracking().Where(x => x.ControlId == controlId).OrderBy(x => x.MappedAt).ToListAsync(ct);
        if (maps.Count == 0) return [];
        var docIds = maps.Select(x => x.DocumentId).Distinct().ToList();
        var docMap = (await docs.GetManyAsync(docIds, ct)).ToDictionary(d => d.Id);
        var schedules = await reviews.GetSchedulesAsync(docIds, ct);
        var rows = new List<ControlDocumentRow>();
        var cache = new Dictionary<Guid, (string? Version, DateOnly? Approved, int? Pct)>();
        foreach (var x in maps)
        {
            if (!docMap.TryGetValue(x.DocumentId, out var d)) continue;
            if (!cache.TryGetValue(d.Id, out var facts))
            {
                var pub = await versions.GetPublishedAsync(d.Id, ct);
                int? pct = null;
                if (d.AttestationRequired || pub is not null)
                {
                    var roll = await attestations.RollupForDocumentAsync(d.Id, ct);
                    pct = roll.Assigned > 0 ? roll.CompletionPct : null;
                }
                facts = (pub?.Label is { } l ? "v" + l : d.CurrentVersionLabel, pub?.ApprovedAt is { } at ? DateOnly.FromDateTime(at.UtcDateTime) : d.EffectiveDate, pct);
                cache[d.Id] = facts;
            }
            var next = schedules.TryGetValue(d.Id, out var s) ? s.NextReviewDate : d.NextReviewDate;
            rows.Add(new ControlDocumentRow(x.Id, d.Id, d.Code, d.TitleEn, d.TitleAr, facts.Version, d.Status, facts.Approved, next, facts.Pct, x.Coverage,
                x.ClauseNumber, x.AiSuggested, x.ExternalRefs, access.MayMap(d)));
        }
        return rows;
    }

    public async Task<ControlEvidence?> BuildAsync(Guid controlId, DateOnly? asOf, CancellationToken ct)
    {
        var m = await coverage.ModelAsync(ct);
        var ctl = m.Controls.FirstOrDefault(c => c.Id == controlId);
        if (ctl is null) return null;
        var fw = m.Frameworks.First(f => f.Id == ctl.FrameworkId);
        var dom = m.Domains.FirstOrDefault(d => d.Id == ctl.DomainId);
        var rows = await DocumentRowsAsync(ctl.Id, m, ct);
        return new ControlEvidence(FrameworkService.ControlInfoOf(ctl, m), fw.NameEn ?? fw.Short, dom?.NameEn ?? dom?.NameAr,
            rows.Select(r => new EvidenceDocument(r.DocumentId, r.Code, r.TitleEn, r.TitleAr, r.Version, r.Status, r.ApprovedOn, r.NextReview, r.AttestationPct,
                r.Coverage, r.ClauseNumber, r.ExternalRefs)).ToList(), clock.UtcNow);
    }

    // ── AI suggestions (AI-07; generation is M22) ───────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<SuggestionRow>> SuggestionsAsync(string? status, CancellationToken ct)
    {
        await access.RequireAiAsync(ct);
        if (!access.CanSeeCoverage && !access.CanMapAny) throw new ForbiddenException();
        var m = await coverage.ModelAsync(ct);
        var q = db.Suggestions.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status) && status != "all") q = q.Where(s => s.Status == status);
        var list = await q.OrderByDescending(s => s.Confidence).ThenBy(s => s.CreatedAt).ToListAsync(ct);
        var docMap = (await docs.GetManyAsync(list.Select(s => s.DocumentId).Distinct().ToList(), ct)).ToDictionary(d => d.Id);
        var byId = m.Controls.ToDictionary(c => c.Id);
        var fws = m.Frameworks.ToDictionary(f => f.Id);
        return list.Where(s => docMap.ContainsKey(s.DocumentId) && byId.ContainsKey(s.ControlId))
            .Where(s => access.CanSeeCoverage || access.MayMap(docMap[s.DocumentId]))
            .Select(s =>
            {
                var d = docMap[s.DocumentId]; var c = byId[s.ControlId];
                return new SuggestionRow(s.Id, d.Id, d.Code, d.TitleEn, d.TitleAr, s.ClauseNumber, s.ExcerptEn, s.ExcerptAr, c.Id, c.Code, c.TitleEn, c.TitleAr,
                    fws[c.FrameworkId].Short, s.Confidence, s.Model, s.Status, s.Status == SuggestionStatuses.New && access.MayMap(d));
            }).ToList();
    }

    public Task<SuggestionRow> AcceptAsync(Guid id, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            await access.RequireAiAsync(c);
            var s = await db.Suggestions.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("suggestion_not_found");
            var doc = await docs.GetForUserAsync(s.DocumentId, c) ?? throw new NotFoundException("suggestion_not_found");
            if (!access.MayMap(doc)) throw new ForbiddenException("not_document_owner");
            await AcceptCoreAsync(s, doc, c);
            await mappings.AfterChangeAsync([doc.Id], c);
            return (await SuggestionsAsync("all", c)).First(x => x.Id == s.Id);
        }, ct);

    private async Task AcceptCoreAsync(MappingSuggestion s, DocumentInfo doc, CancellationToken ct)
    {
        if (s.Status != SuggestionStatuses.New) throw new ConflictException("suggestion_decided");
        var existing = await db.Mappings.FirstOrDefaultAsync(x => x.ControlId == s.ControlId && x.DocumentId == s.DocumentId && x.ClauseStableKey == s.ClauseStableKey, ct);
        var mapping = existing ?? await mappings.CreateAsync(doc, s.ControlId, s.ClauseStableKey, CoverageLevels.Partial, null, null, ai: true, suggestionId: s.Id, ct);
        s.Status = SuggestionStatuses.Accepted;
        s.DecidedBy = access.Me;
        s.DecidedAt = clock.UtcNow;
        s.MappingId = mapping.Id;
        await db.SaveChangesAsync(ct);
        audit.Record("suggestion.accepted", "mapping_suggestion", s.Id.ToString(), null, new { s.Confidence, mapping = mapping.Id });
    }

    public Task<SuggestionRow> DismissAsync(Guid id, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            await access.RequireAiAsync(c);
            var s = await db.Suggestions.FirstOrDefaultAsync(x => x.Id == id, c) ?? throw new NotFoundException("suggestion_not_found");
            var doc = await docs.GetForUserAsync(s.DocumentId, c) ?? throw new NotFoundException("suggestion_not_found");
            if (!access.MayMap(doc)) throw new ForbiddenException("not_document_owner");
            if (s.Status != SuggestionStatuses.New) throw new ConflictException("suggestion_decided");
            s.Status = SuggestionStatuses.Dismissed; s.DecidedBy = access.Me; s.DecidedAt = clock.UtcNow;
            await db.SaveChangesAsync(c);
            audit.Record("suggestion.dismissed", "mapping_suggestion", s.Id.ToString(), null, new { s.Confidence });
            return (await SuggestionsAsync("all", c)).First(x => x.Id == s.Id);
        }, ct);

    /// <summary>"Accept all ≥ n%": new suggestions at or above the threshold; rows on documents the caller may not map are skipped and listed.</summary>
    public Task<BulkAcceptResult> AcceptBulkAsync(decimal minConfidence, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            await access.RequireAiAsync(c);
            if (!access.CanMapAny) throw new ForbiddenException();
            var list = await db.Suggestions.Where(s => s.Status == SuggestionStatuses.New && s.Confidence >= minConfidence).OrderByDescending(s => s.Confidence).ToListAsync(c);
            var docMap = (await docs.GetManyAsync(list.Select(s => s.DocumentId).Distinct().ToList(), c)).ToDictionary(d => d.Id);
            var skipped = new List<Guid>();
            var touched = new HashSet<Guid>();
            foreach (var s in list)
            {
                if (!docMap.TryGetValue(s.DocumentId, out var d) || !access.MayMap(d) || await docs.GetForUserAsync(d.Id, c) is null) { skipped.Add(s.Id); continue; }
                await AcceptCoreAsync(s, d, c);
                touched.Add(d.Id);
            }
            if (touched.Count > 0) await mappings.AfterChangeAsync(touched, c);
            audit.Record("suggestion.bulk_accepted", "mapping_suggestion", "bulk", null, new { minConfidence, accepted = list.Count - skipped.Count, skipped = skipped.Count });
            return new BulkAcceptResult(list.Count - skipped.Count, skipped);
        }, ct);

    public Task<int> AddAsync(IReadOnlyList<SuggestionInput> suggestions, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            var m = await coverage.ModelAsync(c);
            var n = 0;
            foreach (var s in suggestions)
            {
                var ctl = s.ControlId is { } id ? m.Controls.FirstOrDefault(x => x.Id == id)
                    : m.Controls.FirstOrDefault(x => string.Equals(x.Code, s.ControlCode, StringComparison.OrdinalIgnoreCase));
                if (ctl is null || s.Confidence is < 0 or > 100) continue;
                if (await db.Suggestions.AnyAsync(x => x.Status == SuggestionStatuses.New && x.DocumentId == s.DocumentId && x.ControlId == ctl.Id
                        && x.ClauseStableKey == s.ClauseStableKey, c)) continue;
                db.Suggestions.Add(new MappingSuggestion
                {
                    Id = Guid.CreateVersion7(), DocumentId = s.DocumentId, ClauseStableKey = s.ClauseStableKey, ClauseNumber = s.ClauseNumber,
                    ExcerptEn = s.ExcerptEn, ExcerptAr = s.ExcerptAr, ControlId = ctl.Id, Confidence = s.Confidence, Model = s.Model, CreatedAt = clock.UtcNow,
                });
                n++;
            }
            await db.SaveChangesAsync(c);
            return n;
        }, ct);
}
