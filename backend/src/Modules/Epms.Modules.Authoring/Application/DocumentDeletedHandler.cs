using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Modules.Authoring.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Authoring.Application;

/// <summary>
/// Lib.DocumentDeleted (G-M05-1): the content of a deleted draft goes with it: attachments, language variants (clauses and comment threads
/// cascade) and export jobs. The content guard allows it because the versions are drafts or already gone.
/// </summary>
internal sealed class DocumentDeletedHandler(AutDbContext db, IUnitOfWork uow) : IIntegrationEventHandler<DocumentDeleted>
{
    public Task HandleAsync(DocumentDeleted e, CancellationToken ct) => uow.ExecuteAsync(async c =>
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM aut.attachment WHERE version_id IN (SELECT version_id FROM aut.content_variant WHERE document_id = {e.DocumentId})", c);
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM aut.content_variant WHERE document_id = {e.DocumentId}", c);
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM aut.export_job WHERE document_id = {e.DocumentId}", c);
    }, ct);
}
