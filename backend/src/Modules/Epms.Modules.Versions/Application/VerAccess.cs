using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Versions.Domain;

namespace Epms.Modules.Versions.Application;

/// <summary>Version permission keys this module checks besides the document ones (catalogue: packages/permissions/catalogue.json).</summary>
public static class VerPermissions
{
    public const string ReviewApprove = "wf.review_approve", AuditView = "audit.view";
}

/// <summary>
/// Who may see which version (VER-06, M05 §6.1). Permissions only (SDC-23):
/// - the published version: anyone who can see the document (M03 rule);
/// - prior versions (superseded, retired, archived): doc.view_drafts ("all", or "own" on an owned document), reviewers and approvers
///   (wf.review_approve), auditors (audit.view), editors of the document, and anyone else only when the type's prior_versions_visible is on;
/// - draft and in-review versions: doc.view_drafts as above, the draft's author and co-authors, or edit rights ("all" / owner).
/// Anything else answers 404 so a version's existence never leaks.
/// </summary>
internal sealed class VerAccess(ICurrentUser me, IPermissionService permissions, IDocumentCatalogue docs, IDocumentTypeCatalogue types)
{
    public Guid Me => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");

    private bool ViewsDrafts(DocumentInfo d) =>
        permissions.HasAnyScope(LibPermissions.ViewDrafts, Scope.All)
        || (permissions.HasAnyScope(LibPermissions.ViewDrafts, Scope.Own, Scope.OwnDocs) && d.OwnerId == Me);

    private bool Edits(DocumentInfo d) =>
        permissions.HasAnyScope(LibPermissions.Edit, Scope.All) || (permissions.Has(LibPermissions.Edit) && d.OwnerId == Me);

    /// <summary>Holders of the "versions" view (mockup EXTRA.versions): history and compare for every visible document.</summary>
    public bool SeesHistory(DocumentInfo d) =>
        ViewsDrafts(d) || Edits(d) || permissions.Has(VerPermissions.ReviewApprove) || permissions.Has(VerPermissions.AuditView);

    /// <summary>Holds doc.edit in any scope (an author), whatever the document.</summary>
    public bool HoldsEdit => permissions.Has(LibPermissions.Edit);

    public bool CanEdit(DocumentInfo d) =>
        d.Status is not (DocumentStatuses.Retired or DocumentStatuses.Archived) && Edits(d);

    public async Task<bool> CanSeeAsync(DocumentInfo d, DocumentVersionInfo v, CancellationToken ct)
    {
        if (v.Status is VersionStatuses.Draft or VersionStatuses.InReview && v.CanBeEditedBy(Me)) return true;
        if (await docs.GetForUserAsync(d.Id, ct) is null) return false;
        return v.Status switch
        {
            VersionStatuses.Published => true,
            VersionStatuses.Superseded or VersionStatuses.Retired or VersionStatuses.Archived =>
                SeesHistory(d) || (await types.GetAsync(d.TypeCode, ct))?.PriorVersionsVisible == true,
            _ => ViewsDrafts(d) || Edits(d),
        };
    }

    /// <summary>The document of a version the caller may see; 404 otherwise.</summary>
    public async Task<DocumentInfo> VisibleAsync(DocumentVersionInfo? v, CancellationToken ct)
    {
        if (v is null) throw new NotFoundException("version_not_found");
        var d = await docs.GetAsync(v.DocumentId, ct) ?? throw new NotFoundException("version_not_found");
        return await CanSeeAsync(d, v, ct) ? d : throw new NotFoundException("version_not_found");
    }
}

internal sealed class VersionAccessService(VerAccess access, IVersionQueries versions, IDocumentCatalogue docs) : IVersionAccess
{
    public async Task<bool> CanSeeAsync(Guid versionId, CancellationToken ct)
    {
        var v = await versions.GetAsync(versionId, ct);
        if (v is null || await docs.GetAsync(v.DocumentId, ct) is not { } d) return false;
        return await access.CanSeeAsync(d, v, ct);
    }

    public async Task<bool> CanEditAsync(Guid versionId, CancellationToken ct)
    {
        var v = await versions.GetAsync(versionId, ct);
        if (v is null || await docs.GetAsync(v.DocumentId, ct) is not { } d) return false;
        return d.Status is not (DocumentStatuses.Retired or DocumentStatuses.Archived) && (v.CanBeEditedBy(access.Me) || access.CanEdit(d));
    }

    public async Task<bool> CanReviewAsync(Guid versionId, CancellationToken ct)
    {
        var v = await versions.GetAsync(versionId, ct);
        if (v is null || await docs.GetAsync(v.DocumentId, ct) is not { } d) return false;
        return access.SeesHistory(d) && await access.CanSeeAsync(d, v, ct);
    }
}
