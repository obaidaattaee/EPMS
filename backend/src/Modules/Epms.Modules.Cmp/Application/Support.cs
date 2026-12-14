using Epms.Kernel.Api;
using Epms.Kernel.Events;
using Epms.Kernel.Flags;
using Epms.Kernel.Security;
using Epms.Modules.Cmp.Contracts;
using Epms.Modules.Cmp.Domain;
using Epms.Modules.Cmp.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Cmp.Application;

/// <summary>Who may do what (SDC-23): scopes of cmp.manage_mapping, and document ownership for own_docs.</summary>
internal sealed class CmpAccess(ICurrentUser me, IPermissionService permissions, IFeatureFlags flags)
{
    public Guid Me => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");
    public string Language => me.PreferredLanguage == "ar" ? "ar" : "en";
    /// <summary>Reads frameworks and controls (also own_docs holders, who pick controls when mapping).</summary>
    public bool CanRead => permissions.HasAnyScope(CmpPermissions.Manage, Scope.All, Scope.View, Scope.OwnDocs);
    /// <summary>Coverage, gaps, equivalences and control evidence pages (compliance and auditors).</summary>
    public bool CanSeeCoverage => permissions.HasAnyScope(CmpPermissions.Manage, Scope.All, Scope.View);
    public bool CanManageFrameworks => permissions.HasAnyScope(CmpPermissions.Manage, Scope.All);
    public bool CanMapAll => permissions.HasAnyScope(CmpPermissions.Manage, Scope.All);
    public bool CanMapOwn => permissions.HasAnyScope(CmpPermissions.Manage, Scope.OwnDocs);
    public bool CanMapAny => CanMapAll || CanMapOwn;
    public bool CanExportEvidence => permissions.Has(CmpPermissions.EvidenceExport);

    public bool MayMap(DocumentInfo doc) => CanMapAll || (CanMapOwn && doc.OwnerId == Me);

    public void RequireRead() { if (!CanRead) throw new ForbiddenException(); }
    public void RequireCoverage() { if (!CanSeeCoverage) throw new ForbiddenException(); }
    public void RequireManage() { if (!CanManageFrameworks) throw new ForbiddenException(); }

    public async Task RequireAiAsync(CancellationToken ct)
    {
        if (!await flags.IsEnabledAsync(CmpFlags.AiMapping, ct)) throw new EpmsProblemException(403, "feature_disabled");
    }
}

/// <summary>Everything the coverage rules need for the current (not superseded) frameworks, computed once per request.</summary>
internal sealed class CoverageModel
{
    public required IReadOnlyList<Framework> Frameworks { get; init; }
    public required IReadOnlyList<FrameworkDomain> Domains { get; init; }
    public required IReadOnlyList<Control> Controls { get; init; }
    public required IReadOnlyDictionary<Guid, ControlCoverage> Levels { get; init; }
    public required IReadOnlyDictionary<Guid, FrameworkCoverage> ByFramework { get; init; }
    public required IReadOnlyDictionary<Guid, List<Guid>> DocumentsByControl { get; init; }
    public required IReadOnlySet<Guid> Published { get; init; }

    public ControlCoverage Level(Guid controlId) => Levels.TryGetValue(controlId, out var l) ? l : new ControlCoverage(CoverageLevels.None, false, false);
}

internal sealed class CoverageService(CmpDbContext db, IDocumentCatalogue docs, IOutbox outbox)
{
    private CoverageModel? _model;

    public void Forget() => _model = null;

    public async Task<CoverageModel> ModelAsync(CancellationToken ct) => _model ??= await BuildAsync(ct);

    private async Task<CoverageModel> BuildAsync(CancellationToken ct)
    {
        // Cards keep the order frameworks were first added in: a new version takes its family's place, not the end of the list.
        var firstAdded = await db.Frameworks.AsNoTracking().GroupBy(f => f.Key).Select(g => new { g.Key, At = g.Min(f => f.CreatedAt) }).ToDictionaryAsync(x => x.Key, x => x.At, ct);
        var frameworks = (await db.Frameworks.AsNoTracking().Where(f => f.SupersededById == null).ToListAsync(ct))
            .OrderBy(f => firstAdded.GetValueOrDefault(f.Key, f.CreatedAt)).ThenBy(f => f.Short).ToList();
        var ids = frameworks.Select(f => f.Id).ToList();
        var domains = await db.Domains.AsNoTracking().Where(d => ids.Contains(d.FrameworkId)).OrderBy(d => d.Sort).ThenBy(d => d.Code).ToListAsync(ct);
        var controls = await db.Controls.AsNoTracking().Where(c => ids.Contains(c.FrameworkId)).OrderBy(c => c.Sort).ThenBy(c => c.Code).ToListAsync(ct);
        var controlIds = controls.Select(c => c.Id).ToHashSet();
        var mappings = (await db.Mappings.AsNoTracking().Select(m => new { m.ControlId, m.DocumentId, m.Coverage }).ToListAsync(ct))
            .Where(m => controlIds.Contains(m.ControlId)).ToList();
        var equivalences = await db.Equivalences.AsNoTracking().Select(e => new CoverageEquivalence(e.ControlA, e.ControlB)).ToListAsync(ct);
        var countEq = (await db.Settings.AsNoTracking().FirstOrDefaultAsync(ct))?.CountEquivalenceAsCoverage ?? true;

        var mappedDocs = mappings.Select(m => m.DocumentId).ToHashSet();
        var briefs = await docs.ListBriefsAsync([DocumentStatuses.Published, DocumentStatuses.UnderRevision, DocumentStatuses.Approved], null, ct);
        var published = briefs.Where(b => b.Status != DocumentStatuses.Approved).Select(b => b.Id).ToHashSet();
        var pending = briefs.Where(b => b.Status == DocumentStatuses.Approved && mappedDocs.Contains(b.Id)).Select(b => b.Id).ToHashSet();

        // Lending works only between frameworks in force: an inactive framework neither lends nor borrows coverage.
        var activeFw = frameworks.Where(f => f.Active).Select(f => f.Id).ToHashSet();
        var fwOf = controls.ToDictionary(c => c.Id, c => c.FrameworkId);
        var liveEq = equivalences.Where(e => fwOf.TryGetValue(e.A, out var a) && fwOf.TryGetValue(e.B, out var b) && activeFw.Contains(a) && activeFw.Contains(b));

        var cc = controls.Select(c => new CoverageControl(c.Id, c.FrameworkId, c.DomainId, c.Status == ControlStatuses.Active)).ToList();
        var levels = CoverageCalculator.Levels(cc, mappings.Select(m => new CoverageMapping(m.ControlId, m.DocumentId, m.Coverage)), published, pending, liveEq, countEq);
        var byFw = frameworks.ToDictionary(f => f.Id, f => CoverageCalculator.Framework(f.Id, cc, levels,
            domains.Where(d => d.FrameworkId == f.Id).Select(d => d.Id).ToList()));
        var byControl = mappings.GroupBy(m => m.ControlId).ToDictionary(g => g.Key, g => g.Select(m => m.DocumentId).Distinct().ToList());
        return new CoverageModel
        {
            Frameworks = frameworks, Domains = domains, Controls = controls, Levels = levels, ByFramework = byFw, DocumentsByControl = byControl, Published = published,
        };
    }

    /// <summary>Recomputes every current framework's % ready and emits Cmp.CoverageChanged for those that moved (inside the caller's unit of work).</summary>
    public async Task RecomputeAsync(CancellationToken ct)
    {
        Forget();
        var model = await ModelAsync(ct);
        var tracked = await db.Frameworks.Where(f => f.SupersededById == null).ToListAsync(ct);
        foreach (var f in tracked)
        {
            var pct = model.ByFramework[f.Id].Pct;
            if (f.LastPct == pct) continue;
            var first = f.LastPct is null;
            f.LastPct = pct;
            if (!first) outbox.Publish(new CoverageChanged(f.Id, pct));
        }
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Keeps lib.document.framework_ids / control_ids equal to the document's mappings (current frameworks, active controls).</summary>
internal sealed class TagSync(CmpDbContext db, IDocumentControlTags tags)
{
    public async Task SyncAsync(IEnumerable<Guid> documentIds, CancellationToken ct)
    {
        foreach (var id in documentIds.Distinct())
        {
            var rows = await (from m in db.Mappings
                              join c in db.Controls on m.ControlId equals c.Id
                              join f in db.Frameworks on c.FrameworkId equals f.Id
                              where m.DocumentId == id && f.SupersededById == null && c.Status == ControlStatuses.Active
                              select new { f.Key, c.Code }).ToListAsync(ct);
            await tags.SetAsync(id, rows.Select(r => r.Key).ToList(), rows.Select(r => r.Code).ToList(), ct);
        }
    }
}

internal static class Texts
{
    public static string? Clean(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = s.Trim();
        return t.Length > max ? throw new ValidationFailedException(new Dictionary<string, string[]> { ["text"] = ["too_long"] }) : t;
    }
}

/// <summary>
/// The version mappings attach to: the newest one still on its way to publication (draft, in review or approved — what the editor shows),
/// else the version in force. Used by the mapping modal, the mapping importer and the seed, so clause keys always agree.
/// </summary>
internal static class WorkingVersion
{
    public static async Task<Guid?> ResolveAsync(Epms.Modules.Versions.Contracts.IVersionQueries versions, Guid documentId, CancellationToken ct)
    {
        var all = await versions.ListAsync(documentId, ct);
        return (all.FirstOrDefault(v => v.Status is "draft" or "in_review" or "approved") ?? all.FirstOrDefault(v => v.Status == "published"))?.Id;
    }
}
