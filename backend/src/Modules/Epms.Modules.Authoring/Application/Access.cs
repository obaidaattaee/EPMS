using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;

namespace Epms.Modules.Authoring.Application;

/// <summary>
/// Who may read and write a draft. Write: doc.edit with scope "all", or scope "own" on a document the caller owns or co-authors
/// (the draft's author and co-authors, D-M04-2). The version must be an open draft of a document that isn't retired or archived.
/// Read: see <see cref="CanViewAsync"/>.
/// </summary>
internal sealed class AutAccess(ICurrentUser me, IPermissionService permissions, IDocumentCatalogue docs, IVersionReviewers reviewers)
{
    public Guid Me => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");

    public bool CanEdit(DocumentInfo d, DocumentVersionInfo? v) =>
        d.Status is not (DocumentStatuses.Retired or DocumentStatuses.Archived)
        && (v is null || v.IsDraft)
        && (permissions.HasAnyScope(LibPermissions.Edit, Scope.All)
            || (permissions.HasAnyScope(LibPermissions.Edit, Scope.Own, Scope.OwnDocs) && (d.OwnerId == Me || (v?.CanBeEditedBy(Me) ?? false))));

    /// <summary>Owner or a document admin: may start a new version and choose co-authors.</summary>
    public bool CanManage(DocumentInfo d) =>
        d.Status is not (DocumentStatuses.Retired or DocumentStatuses.Archived)
        && (permissions.HasAnyScope(LibPermissions.Edit, Scope.All) || (permissions.Has(LibPermissions.Edit) && d.OwnerId == Me));

    /// <summary>
    /// The document must be visible (M03 rule). An unpublished version (draft or in review) additionally needs doc.view_drafts ("all",
    /// or "own" on a document the caller owns), or edit rights on it: readers of a published document never see a revision in progress.
    /// The draft's author and co-authors always can. M08 adds assigned reviewers.
    /// </summary>
    public async Task<bool> CanViewAsync(DocumentInfo d, DocumentVersionInfo? v, CancellationToken ct)
    {
        if (v?.CanBeEditedBy(Me) ?? false) return true;
        if (await docs.GetForUserAsync(d.Id, ct) is null) return false;
        if (v is { IsDraft: false } && await reviewers.IsOpenReviewerAsync(v.Id, Me, includeDelegators: true, ct)) return true;
        if (v is null) return true;
        return permissions.HasAnyScope(LibPermissions.ViewDrafts, Scope.All)
            || (permissions.HasAnyScope(LibPermissions.ViewDrafts, Scope.Own, Scope.OwnDocs) && d.OwnerId == Me)
            || CanEdit(d, v);
    }

    /// <summary>The document if the caller may read it; 404 otherwise (never reveals that it exists).</summary>
    public async Task<DocumentInfo> ViewableAsync(Guid documentId, DocumentVersionInfo? v, CancellationToken ct)
    {
        var d = await docs.GetAsync(documentId, ct) ?? throw new NotFoundException("document_not_found");
        return await CanViewAsync(d, v, ct) ? d : throw new NotFoundException("document_not_found");
    }

    /// <summary>New threads and replies: whoever may edit the draft, and the assignee of an open task on a version in review (G-M04-2).</summary>
    public async Task<bool> CanCommentAsync(DocumentInfo d, DocumentVersionInfo v, CancellationToken ct) =>
        CanEdit(d, v) || (!v.IsDraft && d.Status is not (DocumentStatuses.Retired or DocumentStatuses.Archived) && await reviewers.IsOpenReviewerAsync(v.Id, Me, includeDelegators: false, ct));

    public async Task<DocumentInfo> CommentableAsync(Guid documentId, DocumentVersionInfo v, CancellationToken ct)
    {
        var d = await ViewableAsync(documentId, v, ct);
        if (await CanCommentAsync(d, v, ct)) return d;
        throw v.IsDraft ? new EpmsProblemException(403, "forbidden") : new EpmsProblemException(409, "version_locked");
    }

    public async Task<DocumentInfo> EditableAsync(Guid documentId, DocumentVersionInfo? v, CancellationToken ct)
    {
        var d = await ViewableAsync(documentId, v, ct);
        if (v is { IsDraft: false }) throw new EpmsProblemException(409, "version_locked");
        return CanEdit(d, v) ? d : throw new EpmsProblemException(403, "forbidden");
    }
}

/// <summary>If-Match on writes (API-05): 428 when missing, 412 when stale.</summary>
internal static class Preconditions
{
    public static void Check(string? header, long currentVersion)
    {
        if (string.IsNullOrWhiteSpace(header)) throw new EpmsProblemException(428, "precondition_required");
        var tags = header.Split(',').Select(t => t.Trim().Replace("W/", "", StringComparison.Ordinal));
        if (!tags.Contains(ETags.For(currentVersion)) && !tags.Contains("*")) throw new PreconditionFailedException();
    }
}
