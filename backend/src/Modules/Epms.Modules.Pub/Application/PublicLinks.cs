using System.Text.RegularExpressions;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Flags;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Kernel.Time;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Pub.Domain;
using Epms.Modules.Pub.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Pub.Application;

/// <summary>PUB-07 (Could, flag <c>pub.public</c>, off by default): a public read-only page for Public documents in force.</summary>
internal sealed partial class PublicLinkService(PubDbContext db, IUnitOfWork uow, IPermissionService permissions, ICurrentUser me, IAuditWriter audit,
    IFeatureFlags flags, IClock clock, IDocumentCatalogue docs, IPublishedContentProvider published, ITenantContext tenant)
{
    public const string Flag = "pub.public";

    public async Task<object> CreateAsync(Guid documentId, string? slug, CancellationToken ct)
    {
        permissions.Require(PubPermissions.PublishRetire);
        await flags.RequireAsync(Flag, ct);
        return await uow.ExecuteAsync<object>(async c =>
        {
            var d = await docs.GetAsync(documentId, c) ?? throw new NotFoundException("document_not_found");
            if (d.Classification != Classifications.Public) throw new EpmsProblemException(422, "classification_not_public");
            if (d.Status != DocumentStatuses.Published) throw new EpmsProblemException(409, "not_published");
            var wanted = Slug(string.IsNullOrWhiteSpace(slug) ? d.TitleEn ?? d.Code : slug);
            if (wanted.Length == 0) throw new EpmsProblemException(422, "slug_invalid");
            var link = await db.PublicLinks.FirstOrDefaultAsync(l => l.DocumentId == documentId, c);
            if (await db.PublicLinks.AnyAsync(l => l.Slug == wanted && l.DocumentId != documentId, c)) throw new EpmsProblemException(409, "slug_taken");
            if (link is null)
            {
                link = new PublicLink { Id = Guid.CreateVersion7(), DocumentId = documentId, Slug = wanted, CreatedBy = Guid.TryParse(me.UserId, out var u) ? u : null, CreatedAt = clock.UtcNow };
                db.PublicLinks.Add(link);
            }
            else { link.Slug = wanted; link.Enabled = true; }
            await db.SaveChangesAsync(c);
            audit.Record("pub.public_link.saved", "lib.document", d.Code, null, new { link.Slug });
            return new { link.Id, link.Slug, url = $"/public/{tenant.Tenant?.Slug}/docs/{link.Slug}" };
        }, ct);
    }

    public async Task DisableAsync(Guid documentId, CancellationToken ct)
    {
        permissions.Require(PubPermissions.PublishRetire);
        await uow.ExecuteAsync(async c =>
        {
            var link = await db.PublicLinks.FirstOrDefaultAsync(l => l.DocumentId == documentId, c) ?? throw new NotFoundException("public_link_not_found");
            link.Enabled = false;
            await db.SaveChangesAsync(c);
            audit.Record("pub.public_link.disabled", "lib.document", documentId.ToString(), null, new { link.Slug });
        }, ct);
    }

    /// <summary>The public page: only a Public document in force, through an enabled link, while the flag is on. Anything else is 404.</summary>
    public async Task<object> ReadAsync(string tenantSlug, string slug, CancellationToken ct)
    {
        if (!string.Equals(tenant.Tenant?.Slug, tenantSlug, StringComparison.OrdinalIgnoreCase)) throw new NotFoundException();
        if (!await flags.IsEnabledAsync(Flag, ct)) throw new NotFoundException();
        var link = await db.PublicLinks.AsNoTracking().FirstOrDefaultAsync(l => l.Slug == slug && l.Enabled, ct) ?? throw new NotFoundException();
        var d = await docs.GetAsync(link.DocumentId, ct);
        if (d is null || d.Classification != Classifications.Public || d.Status != DocumentStatuses.Published) throw new NotFoundException();
        var content = await published.GetAsync(d.Id, ct);
        return new
        {
            tenant = new { tenant.Tenant!.Slug, tenant.Tenant.NameEn, tenant.Tenant.NameAr }, d.Code, d.TitleEn, d.TitleAr, version = content?.VersionLabel ?? d.CurrentVersionLabel,
            d.EffectiveDate, d.MasterLanguage,
            clauses = content?.Clauses.Select(c => new { c.StableKey, c.Number, c.Heading, c.TextEn, c.TextAr }) ?? [],
        };
    }

    public static string Slug(string text)
    {
        var s = SlugRx().Replace(text.Trim().ToLowerInvariant(), "-").Trim('-');
        return s.Length > 80 ? s[..80].Trim('-') : s;
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex SlugRx();
}
