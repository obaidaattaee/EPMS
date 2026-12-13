using Epms.Kernel.Tasks;
using Epms.Modules.Att.Domain;
using Epms.Modules.Att.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Att.Application;

/// <summary>
/// My Tasks rows for open acknowledgment requests (M12, ITaskSource). Only published documents: a request on a retired document is cancelled
/// by the retire handler, and nothing else can be read and acknowledged.
/// </summary>
internal sealed class AttestTaskSource(AttDbContext db, IDocumentCatalogue docs) : ITaskSource
{
    /// <summary>Requests due within this window show as "due soon".</summary>
    internal static readonly TimeSpan DueSoon = TimeSpan.FromDays(3);

    public string Type => TaskTypes.Attest;

    public async Task<IReadOnlyList<TaskItem>> GetTasksAsync(TaskRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var open = await db.Attestations.AsNoTracking().Where(a => a.UserId == request.UserId && AttStatuses.Open.Contains(a.Status))
            .Select(a => new { a.Id, a.DocumentId, a.VersionLabel, a.DueAt, a.Status }).ToListAsync(ct);
        if (open.Count == 0) return [];
        var documents = (await docs.GetManyAsync([.. open.Select(a => a.DocumentId).Distinct()], ct)).ToDictionary(d => d.Id);
        var items = new List<TaskItem>();
        foreach (var a in open)
        {
            if (!documents.TryGetValue(a.DocumentId, out var d) || d.Status is not (DocumentStatuses.Published or DocumentStatuses.UnderRevision)) continue;
            var status = a.DueAt < request.Now ? TaskStatuses.Overdue : a.DueAt - request.Now <= DueSoon ? TaskStatuses.DueSoon : TaskStatuses.Open;
            items.Add(new TaskItem($"attest:{a.Id}", TaskTypes.Attest, a.Id, d.Code, d.Title("en"), d.TitleAr, a.VersionLabel, a.VersionLabel, a.DueAt, status,
                "pen-line", status == TaskStatuses.Overdue ? "t-red" : "t-navy", $"/documents/{d.Code}", "read"));
        }
        return items;
    }
}

/// <summary>Documents with a request for the user, open or completed (M12 "applicable to me").</summary>
internal sealed class AssignedDocuments(AttDbContext db) : IAssignedDocuments
{
    public async Task<IReadOnlyCollection<Guid>> ForUserAsync(Guid userId, CancellationToken ct) =>
        await db.Attestations.AsNoTracking().Where(a => a.UserId == userId && a.Status != AttStatuses.Cancelled).Select(a => a.DocumentId).Distinct().ToListAsync(ct);
}
