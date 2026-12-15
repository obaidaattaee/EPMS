using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Loc.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Loc.Application;

/// <summary>Lib.DocumentDeleted (G-M05-1): translations of a deleted draft and their clause sync rows (cascade) are removed.</summary>
internal sealed class DocumentDeletedHandler(LocDbContext db, IUnitOfWork uow) : IIntegrationEventHandler<DocumentDeleted>
{
    public Task HandleAsync(DocumentDeleted e, CancellationToken ct) => uow.ExecuteAsync(c =>
        db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM loc.translation WHERE document_id = {e.DocumentId}", c), ct);
}
