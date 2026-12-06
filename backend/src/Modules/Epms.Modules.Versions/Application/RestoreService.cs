using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Versions.Domain;

namespace Epms.Modules.Versions.Application;

/// <summary>
/// Restore a prior version as a new draft (VER-05): the content is copied into a fresh draft based on the version in force, so history
/// is never rewritten and the restored text goes through review like any other change.
/// </summary>
internal sealed class RestoreService(VersionService versions, VerAccess access, IDocumentCatalogue docs, IVersionContentSource content, IDocumentLifecycle lifecycle,
    IUnitOfWork uow, IAuditWriter audit, IOutbox outbox)
{
    public async Task<DocumentVersionInfo> RestoreAsync(Guid sourceVersionId, CancellationToken ct)
    {
        var source = await versions.GetAsync(sourceVersionId, ct) ?? throw new NotFoundException("version_not_found");
        var d = await docs.GetForUserAsync(source.DocumentId, ct) ?? throw new NotFoundException("version_not_found");
        if (!access.CanEdit(d))
        {
            // An author who can't edit this document is told so (403); anyone else learns nothing about the version (404).
            if (!access.HoldsEdit) await access.VisibleAsync(source, ct);
            throw new EpmsProblemException(403, "forbidden");
        }
        await access.VisibleAsync(source, ct);
        if (source.Status is not (VersionStatuses.Superseded or VersionStatuses.Archived or VersionStatuses.Retired or VersionStatuses.Published))
            throw new EpmsProblemException(409, "restore_not_allowed");
        if (d.Status is not (DocumentStatuses.Published or DocumentStatuses.UnderRevision)) throw new EpmsProblemException(409, "restore_not_allowed");
        return await uow.ExecuteAsync(async c =>
        {
            var draft = await versions.CreateRestoredAsync(d.Id, access.Me, d.CurrentVersionLabel, source.Id, c);
            await content.CopyAsync(source.Id, draft.Id, d.Id, c);
            if (d.Status == DocumentStatuses.Published) await lifecycle.RequestStatusAsync(d.Id, DocumentStatuses.UnderRevision, "restore", "ver", c);
            audit.Record("ver.version.restored", "lib.document", d.Code, null,
                new { version = draft.Id, restoredFrom = source.Id, restoredLabel = source.Label, basedOn = draft.BasedOnLabel });
            outbox.Publish(new VersionRestored(draft.Id, d.Id, source.Id));
            return draft;
        }, ct);
    }
}
