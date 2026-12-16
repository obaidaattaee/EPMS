using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Pub.Domain;
using Epms.Modules.Pub.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Pub.Application;

/// <summary>
/// The "applicable to me" port for M03. It only needs the Pub tables: Lib's applicability rule resolves it while the document catalogue is being built,
/// so anything that depends back on Lib here would be a dependency cycle (factory registrations hide it from the container, which then hangs).
/// </summary>
internal sealed class AudienceMembership(PubDbContext db) : IAudienceMembership
{
    public async Task<AudienceMembershipView> ForUserAsync(Guid userId, CancellationToken ct)
    {
        var governed = await db.Publications.AsNoTracking()
            .Where(p => p.Status == PublicationStatuses.Published || p.Status == PublicationStatuses.Retired).Select(p => p.DocumentId).Distinct().ToListAsync(ct);
        var mine = await db.Members.AsNoTracking().Where(m => m.UserId == userId && m.RemovedAt == null)
            .Join(db.Publications.Where(p => p.Status == PublicationStatuses.Published), m => m.PublicationId, p => p.Id, (m, p) => p.DocumentId)
            .Distinct().ToListAsync(ct);
        return new AudienceMembershipView(governed, mine);
    }
}

/// <summary>IPublicationReader and the read screens (publication status, members, document status, external).</summary>
internal sealed class PublicationReader(PubDbContext db, IPermissionService permissions, ICurrentUser me, IDocumentCatalogue docs, IUserDirectory users,
    Epms.Modules.Versions.Contracts.IVersionQueries versions, Epms.Kernel.Tenancy.ITenantContext tenant)
    : IPublicationReader
{
    private Guid? Me => Guid.TryParse(me.UserId, out var id) ? id : null;

    private async Task<PublicationInfo?> MapAsync(Publication? p, CancellationToken ct)
    {
        if (p is null) return null;
        var rule = await db.AudienceRules.AsNoTracking().FirstAsync(r => r.Id == p.AudienceRuleId, ct);
        var count = p.Status == PublicationStatuses.Published && !p.Materialising
            ? await db.Members.CountAsync(m => m.PublicationId == p.Id && m.RemovedAt == null, ct)
            : p.AudienceCountAtPublish;
        var pending = await db.Retirements.AnyAsync(r => r.DocumentId == p.DocumentId && r.UndoneAt == null && r.RetiredAt == null, ct);
        return new PublicationInfo(p.Id, p.DocumentId, p.VersionId, p.VersionLabel, p.Languages, p.Status, p.EffectiveAt, p.PublishedAt, p.PublishedBy,
            p.AudienceRuleId, AudienceJson.Read(rule.Rules), rule.Dynamic, count, p.Silent,
            new AttestationSettings(p.AttestationRequired, p.AttestationDueDays, p.Frequency, p.FrequencyMonths, AudienceJson.ReadProof(p.ReadProof), p.QuizRequired,
                p.CampaignId),
            p.MasterOnlyBanner, p.ExternalVisible, p.Public, p.Materialising, pending);
    }

    public async Task<PublicationInfo?> GetAsync(Guid publicationId, CancellationToken ct) =>
        await MapAsync(await db.Publications.AsNoTracking().FirstOrDefaultAsync(p => p.Id == publicationId, ct), ct);

    public async Task<AttestationSettings?> AttestationSettingsAsync(Guid publicationId, CancellationToken ct)
    {
        var p = await db.Publications.AsNoTracking().Where(x => x.Id == publicationId)
            .Select(x => new { x.AttestationRequired, x.AttestationDueDays, x.Frequency, x.FrequencyMonths, x.ReadProof, x.QuizRequired, x.CampaignId })
            .FirstOrDefaultAsync(ct);
        return p is null ? null
            : new AttestationSettings(p.AttestationRequired, p.AttestationDueDays, p.Frequency, p.FrequencyMonths, AudienceJson.ReadProof(p.ReadProof), p.QuizRequired, p.CampaignId);
    }

    public async Task<PublicationInfo?> CurrentAsync(Guid documentId, string? language, CancellationToken ct)
    {
        var q = db.Publications.AsNoTracking().Where(p => p.DocumentId == documentId && p.Status == PublicationStatuses.Published);
        if (language is not null) q = q.Where(p => db.PublicationLanguages.Any(l => l.PublicationId == p.Id && l.Language == language && l.Status == PublicationStatuses.Published));
        return await MapAsync(await q.OrderByDescending(p => p.PublishedAt).FirstOrDefaultAsync(ct), ct);
    }

    public async Task<IReadOnlyList<Guid>> MembersAsync(Guid publicationId, CancellationToken ct) =>
        await db.Members.AsNoTracking().Where(m => m.PublicationId == publicationId && m.RemovedAt == null).Select(m => m.UserId).ToListAsync(ct);

    public async Task<bool> AcceptsNewAssignmentsAsync(Guid documentId, CancellationToken ct) =>
        !await db.Retirements.AnyAsync(r => r.DocumentId == documentId && r.UndoneAt == null, ct)
        && await db.Publications.AnyAsync(p => p.DocumentId == documentId && p.Status == PublicationStatuses.Published, ct);


    // ── Screens ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    private void RequireReader()
    {
        if (!permissions.Has(PubPermissions.PublishRetire) && !permissions.Has(PubPermissions.ManageCampaigns) && !permissions.Has(PubPermissions.AuditView)
            && !permissions.HasAnyScope(LibPermissions.ViewDrafts, "all"))
            throw new ForbiddenException();
    }

    public async Task<PublicationInfo> GetForScreenAsync(Guid publicationId, CancellationToken ct)
    {
        RequireReader();
        return await GetAsync(publicationId, ct) ?? throw new NotFoundException("publication_not_found");
    }

    public async Task<object> MembersPageAsync(Guid publicationId, string? cursor, int limit, CancellationToken ct)
    {
        if (!permissions.Has(PubPermissions.PublishRetire) && !permissions.Has(PubPermissions.ManageCampaigns) && !permissions.Has(PubPermissions.AuditView))
            throw new ForbiddenException();
        if (!await db.Publications.AnyAsync(p => p.Id == publicationId, ct)) throw new NotFoundException("publication_not_found");
        var offset = int.TryParse(cursor, out var o) && o > 0 ? o : 0;
        limit = Math.Clamp(limit, 1, 200);
        var rows = await db.Members.AsNoTracking().Where(m => m.PublicationId == publicationId)
            .OrderBy(m => m.RemovedAt != null).ThenBy(m => m.AddedAt).ThenBy(m => m.UserId).Skip(offset).Take(limit + 1).ToListAsync(ct);
        var people = (await users.GetManyAsync(rows.Select(r => r.UserId).ToList(), ct)).ToDictionary(u => u.Id);
        return new
        {
            items = rows.Take(limit).Select(r => new
            {
                r.UserId, nameEn = people.GetValueOrDefault(r.UserId)?.NameEn, nameAr = people.GetValueOrDefault(r.UserId)?.NameAr,
                unitEn = people.GetValueOrDefault(r.UserId)?.OrgUnitEn, unitAr = people.GetValueOrDefault(r.UserId)?.OrgUnitAr,
                r.Reason, r.AddedAt, r.RemovedAt, r.RemovedReason,
            }),
            next = rows.Count > limit ? (offset + limit).ToString() : null,
        };
    }

    /// <summary>What the document page needs: the publication in force, a schedule, a pending retirement, and what the caller may do.</summary>
    public async Task<object> DocumentStatusAsync(Guid documentId, CancellationToken ct)
    {
        var d = await docs.GetForUserAsync(documentId, ct) ?? throw new NotFoundException("document_not_found");
        var canPublish = permissions.Has(PubPermissions.PublishRetire);
        var current = await db.Publications.AsNoTracking().Where(p => p.DocumentId == documentId && p.Status == PublicationStatuses.Published)
            .OrderByDescending(p => p.PublishedAt).FirstOrDefaultAsync(ct);
        var scheduled = await db.Publications.AsNoTracking().FirstOrDefaultAsync(p => p.DocumentId == documentId && p.Status == PublicationStatuses.Scheduled, ct);
        var retirement = await db.Retirements.AsNoTracking().Where(r => r.DocumentId == documentId && r.UndoneAt == null)
            .OrderByDescending(r => r.RequestedAt).FirstOrDefaultAsync(ct);
        var affected = current is null ? 0 : await db.Members.CountAsync(m => m.PublicationId == current.Id && m.RemovedAt == null, ct);
        // A document in force can carry a newer approved version: publishing is about the version, not the document status.
        var hasApproved = canPublish && (await versions.ListAsync(documentId, ct)).Any(v => v.Status == "approved");
        var link = canPublish ? await db.PublicLinks.AsNoTracking().FirstOrDefaultAsync(l => l.DocumentId == documentId && l.Enabled, ct) : null;
        return new
        {
            current = current is null ? null : new { current.Id, current.VersionLabel, current.PublishedAt, current.MasterOnlyBanner, current.Languages, audience = affected },
            scheduled = scheduled is null ? null : new { scheduled.Id, scheduled.VersionLabel, scheduled.EffectiveAt },
            retirement = retirement is null || retirement.State == "retired" && d.Status != DocumentStatuses.Retired ? null
                : new { retirement.Id, state = retirement.State, retirement.UndoUntil, retirement.EffectiveOn, retirement.Reason, retirement.RetiredAt },
            affected,
            canPublish = hasApproved && scheduled is null,
            canRetire = canPublish && d.Status == DocumentStatuses.Published && (retirement is null || retirement.State == "retired"),
            canCancelRetirement = canPublish && retirement?.State == "scheduled",
            canWithdraw = hasApproved,
            publicLink = link is null ? null : new { link.Slug, url = $"/public/{tenant.Tenant?.Slug}/docs/{link.Slug}" },
            publicAllowed = canPublish && d.Classification == Classifications.Public && d.Status == DocumentStatuses.Published,
        };
    }

    /// <summary>PUB-06: the documents assigned to the calling external user (open audience membership of a publication in force).</summary>
    public async Task<object> ExternalDocumentsAsync(CancellationToken ct)
    {
        if (!me.IsExternal) throw new ForbiddenException();
        var uid = Me ?? throw new ForbiddenException();
        var ids = await db.Members.AsNoTracking().Where(m => m.UserId == uid && m.RemovedAt == null)
            .Join(db.Publications.Where(p => p.Status == PublicationStatuses.Published), m => m.PublicationId, p => p.Id, (m, p) => p.DocumentId)
            .Distinct().ToListAsync(ct);
        var list = await docs.GetManyAsync(ids, ct);
        return new
        {
            items = list.OrderBy(d => d.Code).Select(d => new { d.Id, d.Code, d.TitleEn, d.TitleAr, d.TypeCode, d.Status, d.CurrentVersionLabel, d.EffectiveDate }),
        };
    }
}

/// <summary>No quizzes until M11 registers its own <see cref="IKnowledgeCheck"/>.</summary>
internal sealed class NoKnowledgeCheck : IKnowledgeCheck
{
    public Task<KnowledgeCheckInfo?> GetAsync(Guid versionId, CancellationToken ct) => Task.FromResult<KnowledgeCheckInfo?>(null);
}
