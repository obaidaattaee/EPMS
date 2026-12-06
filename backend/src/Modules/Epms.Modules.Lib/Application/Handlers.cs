using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Imports;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Lib.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Lib.Application;

/// <summary>After a document import commits: rebuild the tenant's search entries and announce Lib.ImportCompleted.</summary>
internal sealed class DocumentImportCompletedHandler(LibIndexer indexer, IUnitOfWork uow, IOutbox outbox) : IIntegrationEventHandler<ImportCompleted>
{
    public async Task HandleAsync(ImportCompleted evt, CancellationToken ct)
    {
        if (evt.ImporterKey != DocumentImporter.ImporterKey) return;
        if (evt.Created > 0) await indexer.RebuildAsync(ct);
        await uow.ExecuteAsync(_ => { outbox.Publish(new LibImportCompleted(evt.ImportId, evt.Created, evt.Failed)); return Task.CompletedTask; }, ct);
    }
}

/// <summary>Flags documents whose owner left (BR-12 "owner inactive"); M13 runs the transfer. Reactivation clears the flag.</summary>
internal sealed class OwnerStatusHandler(LibDbContext db, IUnitOfWork uow, LibIndexer indexer)
    : IIntegrationEventHandler<UserDeactivated>, IIntegrationEventHandler<UserReactivated>
{
    public Task HandleAsync(UserDeactivated evt, CancellationToken ct) => SetAsync(evt.UserId, true, ct);
    public Task HandleAsync(UserReactivated evt, CancellationToken ct) => SetAsync(evt.UserId, false, ct);

    private async Task SetAsync(Guid userId, bool inactive, CancellationToken ct)
    {
        var ids = new List<Guid>();
        await uow.ExecuteAsync(async c =>
        {
            var docs = await db.Documents.Where(d => d.OwnerId == userId && d.OwnerInactive != inactive).ToListAsync(c);
            foreach (var d in docs) d.OwnerInactive = inactive;
            ids.AddRange(docs.Select(d => d.Id));
        }, ct);
        foreach (var id in ids) await indexer.ReindexAsync(id, ct);
    }
}

/// <summary>Real "in use" counts for M02's delete guards (types, categories, classifications, metadata fields, org units).</summary>
internal sealed class LibConfigUsageCounter(LibDbContext db, ITaxonomy taxonomy) : IConfigUsageCounter
{
    public async Task<ConfigUsage> CountAsync(CancellationToken ct)
    {
        var docs = db.Documents.AsNoTracking();
        var byType = await docs.GroupBy(d => d.TypeCode).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var byCatId = await docs.GroupBy(d => d.CategoryId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var cats = await taxonomy.CategoriesAsync(ct);
        var byCat = cats.Where(c => byCatId.ContainsKey(c.Id)).ToDictionary(c => c.Key, c => byCatId[c.Id]);
        var byCls = await docs.GroupBy(d => d.Classification).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var byDept = await docs.GroupBy(d => d.DepartmentCode).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        // Metadata keys that hold a non-empty value, counted in the database (jsonb).
        var byField = await db.Database.SqlQueryRaw<FieldCount>("""
            SELECT k.key AS "Key", count(*)::int AS "N" FROM lib.document d, jsonb_each(d.custom) k
            WHERE k.value IS NOT NULL AND k.value <> 'null'::jsonb AND k.value <> '""'::jsonb GROUP BY k.key
            """).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        return new ConfigUsage(byType, byCat, byCls, byField, byDept);
    }

    internal sealed class FieldCount
    {
        public string Key { get; set; } = "";
        public int N { get; set; }
    }
}
