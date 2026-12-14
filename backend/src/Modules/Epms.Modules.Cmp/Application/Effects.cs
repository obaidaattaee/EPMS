using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Cmp.Infrastructure;
using Epms.Modules.Pub.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Cmp.Application;

/// <summary>A document's coverage changes when its published state does (only published documents cover controls): recompute the % ready,
/// emit Cmp.CoverageChanged for frameworks that moved, and refresh the document's tags. Idempotent, so redelivery is harmless (SDC-07).</summary>
internal sealed class PublicationEffects(CmpDbContext db, CoverageService coverage, TagSync tags, IUnitOfWork uow) :
    IIntegrationEventHandler<VersionPublished>, IIntegrationEventHandler<DocumentRetired>, IIntegrationEventHandler<RetireUndone>,
    IIntegrationEventHandler<DocumentWithdrawn>
{
    public Task HandleAsync(VersionPublished evt, CancellationToken ct) => RecomputeAsync(evt.DocumentId, ct);
    public Task HandleAsync(DocumentRetired evt, CancellationToken ct) => RecomputeAsync(evt.DocumentId, ct);
    public Task HandleAsync(RetireUndone evt, CancellationToken ct) => RecomputeAsync(evt.DocumentId, ct);
    public Task HandleAsync(DocumentWithdrawn evt, CancellationToken ct) => RecomputeAsync(evt.DocumentId, ct);

    private Task RecomputeAsync(Guid documentId, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            if (!await db.Mappings.AnyAsync(m => m.DocumentId == documentId, c)) return;
            await tags.SyncAsync([documentId], c);
            await coverage.RecomputeAsync(c);
        }, ct);
}

/// <summary>Nightly coverage snapshot per framework (M17 trends).</summary>
internal sealed class CoverageSnapshotJob(CoverageReads reads, IUnitOfWork uow, ITenantCalendar calendar) : ITenantJob
{
    public async Task RunAsync(TenantJobContext context, CancellationToken ct)
    {
        await calendar.GetAsync(ct);
        await uow.ExecuteAsync(c => reads.SnapshotAsync(calendar.Today, c), ct);
    }
}
