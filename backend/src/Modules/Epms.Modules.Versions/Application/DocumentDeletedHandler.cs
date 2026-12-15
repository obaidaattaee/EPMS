using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Versions.Application;

/// <summary>
/// Lib.DocumentDeleted (G-M05-1): a deleted document was a never-approved draft, so only draft version rows are left; they are removed with it.
/// A version in any other state is immutable (SDC-04) and the trigger would refuse it, so the statement only touches drafts.
/// </summary>
internal sealed class DocumentDeletedHandler(VerDbContext db, IUnitOfWork uow) : IIntegrationEventHandler<DocumentDeleted>
{
    public Task HandleAsync(DocumentDeleted e, CancellationToken ct) => uow.ExecuteAsync(c =>
        db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM ver.document_version WHERE document_id = {e.DocumentId} AND status = 'draft'", c), ct);
}
