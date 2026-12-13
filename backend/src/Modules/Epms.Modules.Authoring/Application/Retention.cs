using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Modules.Authoring.Contracts;
using Epms.Modules.Authoring.Infrastructure;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Authoring.Application;

internal sealed class RevisionStarter(DraftService drafts, IVersionQueries versions, IVersionCommands commands) : IRevisionStarter
{
    public async Task<Guid> StartRevisionAsync(Guid documentId, string changeClass, CancellationToken ct)
    {
        var draft = await versions.GetDraftAsync(documentId, ct);
        var id = draft?.Id ?? (await drafts.NewVersionAsync(documentId, trusted: true, ct)).VersionId;
        if (draft is null || draft.ChangeClass is null)
            await commands.SetChangeInfoAsync(id, new ChangeInfo(changeClass, null, null, null, null, null, false), ct);
        return id;
    }
}

internal sealed class ContentPurger(AutDbContext db, IUnitOfWork uow, IVersionQueries versions) : IContentPurger
{
    public async Task<IReadOnlyList<Guid>> PurgeContentAsync(Guid versionId, CancellationToken ct)
    {
        var v = await versions.GetAsync(versionId, ct) ?? throw new NotFoundException("version_not_found");
        // The database refuses unless the version is stamped purged (aut.guard_version_content, migration 0004).
        if (v.PurgedAt is null) throw new EpmsProblemException(409, "invalid_version_transition");
        return await uow.ExecuteAsync(async c =>
        {
            var files = await db.Attachments.Where(a => a.VersionId == versionId).Select(a => a.FileId).Distinct().ToListAsync(c);
            await db.Attachments.Where(a => a.VersionId == versionId).ExecuteDeleteAsync(c);
            // Clauses and comment threads cascade from their variant.
            await db.Variants.Where(x => x.VersionId == versionId).ExecuteDeleteAsync(c);
            return (IReadOnlyList<Guid>)files;
        }, ct);
    }

    public Task<bool> FileInUseAsync(Guid fileId, CancellationToken ct) =>
        db.Attachments.AnyAsync(a => a.FileId == fileId, ct);
}
