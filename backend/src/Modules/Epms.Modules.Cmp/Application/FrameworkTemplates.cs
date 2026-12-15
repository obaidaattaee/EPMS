using Epms.Kernel.Audit;
using Epms.Kernel.Events;
using Epms.Kernel.Time;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Cmp.Contracts;
using Epms.Modules.Cmp.Domain;
using Epms.Modules.Cmp.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Cmp.Application;

/// <summary>
/// AUT-09 "From a framework template" (G-M04-1): the outline of a current framework for the new-document wizard, and the partial mappings of the
/// new draft's clauses to their controls. Mapping follows the mapping modal's rule (cmp.manage_mapping, all or own documents).
/// </summary>
internal sealed class FrameworkTemplateSource(CmpDbContext db, CmpAccess access, IDocumentCatalogue docs, MappingService mappings, IAuditWriter audit,
    IOutbox outbox, IClock clock) : IFrameworkTemplateSource
{
    public async Task<FrameworkOutline?> OutlineAsync(string frameworkKey, string? domainCode, CancellationToken ct)
    {
        var fw = await db.Frameworks.AsNoTracking().FirstOrDefaultAsync(f => f.Key == frameworkKey && f.SupersededById == null, ct);
        if (fw is null) return null;
        var domains = await db.Domains.AsNoTracking().Where(d => d.FrameworkId == fw.Id && (domainCode == null || d.Code == domainCode))
            .OrderBy(d => d.Sort).ToListAsync(ct);
        if (domainCode is not null && domains.Count == 0) return null;
        var ids = domains.Select(d => d.Id).ToList();
        var controls = await db.Controls.AsNoTracking().Where(c => c.FrameworkId == fw.Id && ids.Contains(c.DomainId) && c.Status == ControlStatuses.Active)
            .OrderBy(c => c.Sort).ToListAsync(ct);
        return new FrameworkOutline(fw.Key, fw.Short, fw.NameEn, fw.NameAr,
            domains.Select(d => new FrameworkOutlineDomain(d.Code, d.NameEn, d.NameAr,
                controls.Where(c => c.DomainId == d.Id).Select(c => new FrameworkOutlineControl(c.Id, c.Code, c.TitleEn, c.TitleAr)).ToList()))
            .Where(d => d.Controls.Count > 0).ToList());
    }

    public async Task<int> MapDraftAsync(Guid documentId, IReadOnlyList<FrameworkClauseLink> links, CancellationToken ct)
    {
        var doc = await docs.GetAsync(documentId, ct);
        if (doc is null || links.Count == 0 || !access.MayMap(doc)) return 0;
        var ids = links.Select(l => l.ControlId).Distinct().ToList();
        var codes = await db.Controls.AsNoTracking().Where(c => ids.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Code, ct);
        var count = 0;
        foreach (var l in links.Where(l => codes.ContainsKey(l.ControlId)))
        {
            if (await db.Mappings.AnyAsync(m => m.ControlId == l.ControlId && m.DocumentId == documentId && m.ClauseStableKey == l.ClauseStableKey, ct)) continue;
            var m = new Mapping
            {
                Id = Guid.CreateVersion7(), ControlId = l.ControlId, DocumentId = documentId, ClauseStableKey = l.ClauseStableKey, ClauseNumber = l.ClauseNumber,
                Coverage = CoverageLevels.Partial, MappedBy = access.Me, MappedAt = clock.UtcNow, ExternalRefs = [],
            };
            db.Mappings.Add(m);
            outbox.Publish(new MappingAdded(m.Id, l.ControlId, codes[l.ControlId], documentId, l.ClauseStableKey, m.Coverage, false));
            count++;
        }
        await db.SaveChangesAsync(ct);
        if (count > 0)
        {
            audit.Record("mapping.added_from_template", "lib.document", doc.Code, null, new { mappings = count });
            await mappings.AfterChangeAsync([documentId], ct);
        }
        return count;
    }
}
