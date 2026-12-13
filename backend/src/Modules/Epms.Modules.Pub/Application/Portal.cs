using Epms.Kernel.Tasks;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Pub.Contracts;
using Epms.Modules.Pub.Infrastructure;
using Epms.Modules.Versions.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Pub.Application;

/// <summary>
/// My Tasks rows for approved versions waiting to be published (M12, ITaskSource), for holders of <c>pub.publish_retire</c>. A version with a
/// scheduled publication is no longer waiting. Due: none (publishing follows the planned effective date, shown in the wizard).
/// </summary>
internal sealed class PublishTaskSource(PubDbContext db, IVersionQueries versions, IDocumentCatalogue docs) : ITaskSource
{
    public string Type => TaskTypes.Publish;

    public async Task<IReadOnlyList<TaskItem>> GetTasksAsync(TaskRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!request.Has(PubPermissions.PublishRetire)) return [];
        var approved = await versions.ListByStatusAsync("approved", ct);
        if (approved.Count == 0) return [];
        var ids = approved.Select(v => v.Id).ToArray();
        var scheduled = await db.Publications.AsNoTracking().Where(p => ids.Contains(p.VersionId) && p.Status == PublicationStatuses.Scheduled)
            .Select(p => p.VersionId).ToListAsync(ct);
        var waiting = approved.Where(v => !scheduled.Contains(v.Id)).ToList();
        var documents = (await docs.GetManyAsync([.. waiting.Select(v => v.DocumentId).Distinct()], ct)).ToDictionary(d => d.Id);
        return [.. waiting.Where(v => documents.ContainsKey(v.DocumentId)).Select(v =>
        {
            var d = documents[v.DocumentId];
            return new TaskItem($"publish:{v.Id}", TaskTypes.Publish, v.Id, d.Code, d.Title("en"), d.TitleAr, v.DisplayLabel, v.DisplayLabel, null,
                Epms.Kernel.Tasks.TaskStatuses.Open, "send", "t-green", $"/documents/{d.Code}/publish", "publish");
        })];
    }
}
