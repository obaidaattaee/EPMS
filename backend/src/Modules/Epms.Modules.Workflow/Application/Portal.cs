using Epms.Kernel.Tasks;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Workflow.Contracts;
using Epms.Modules.Workflow.Infrastructure;
using Microsoft.EntityFrameworkCore;
using WfTaskStatuses = Epms.Modules.Workflow.Domain.TaskStatuses;

namespace Epms.Modules.Workflow.Application;

/// <summary>
/// My Tasks rows for approval tasks assigned to the user (M12, ITaskSource): open tasks of running instances on document versions. Tasks paused by
/// an information request show as paused. Exception approvals arrive with M14's own source.
/// </summary>
internal sealed class ApproveTaskSource(WfDbContext db, IVersionQueries versions, IDocumentCatalogue docs) : ITaskSource
{
    public string Type => TaskTypes.Approve;

    public async Task<IReadOnlyList<TaskItem>> GetTasksAsync(TaskRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var rows = await (from t in db.Tasks.AsNoTracking()
                          join i in db.Instances.AsNoTracking() on t.InstanceId equals i.Id
                          join r in db.StepRuns.AsNoTracking() on t.StepRunId equals r.Id
                          where t.AssigneeId == request.UserId && t.Status == WfTaskStatuses.Open && i.SubjectKind == SubjectKinds.DocumentVersion
                                && (i.Status == InstanceStatuses.Running || i.Status == InstanceStatuses.InfoRequested)
                          select new { t.Id, t.Number, t.DueAt, i.SubjectId, Paused = i.Status == InstanceStatuses.InfoRequested, r.NameEn, r.NameAr })
            .ToListAsync(ct);
        if (rows.Count == 0) return [];
        var info = new Dictionary<Guid, DocumentVersionInfo>();
        foreach (var vid in rows.Select(x => x.SubjectId).Distinct()) if (await versions.GetAsync(vid, ct) is { } v) info[vid] = v;
        var documents = (await docs.GetManyAsync([.. info.Values.Select(v => v.DocumentId).Distinct()], ct)).ToDictionary(d => d.Id);
        var items = new List<TaskItem>();
        foreach (var x in rows)
        {
            if (!info.TryGetValue(x.SubjectId, out var v) || !documents.TryGetValue(v.DocumentId, out var d)) continue;
            var code = $"WT-{x.Number}";
            var status = x.Paused ? TaskStatuses.Paused
                : x.DueAt is { } due && due < request.Now ? TaskStatuses.Overdue
                : x.DueAt is { } soon && soon - request.Now <= TimeSpan.FromDays(2) ? TaskStatuses.DueSoon : TaskStatuses.Open;
            items.Add(new TaskItem($"approve:{x.Id}", TaskTypes.Approve, x.Id, d.Code, d.Title("en"), d.TitleAr, $"{v.DisplayLabel} · {x.NameEn}",
                $"{v.DisplayLabel} · {x.NameAr}", x.DueAt, status, "stamp", status == TaskStatuses.Overdue ? "t-red" : "t-amber", $"/approvals/{code}", "review"));
        }
        return items;
    }
}

internal sealed class DelegationReader(WfDbContext db) : IDelegationReader
{
    public async Task<IReadOnlyList<Guid>> ActingForAsync(Guid delegateId, DateOnly day, CancellationToken ct) =>
        await db.Delegations.AsNoTracking().Where(d => d.ToUser == delegateId && d.StartsOn <= day && d.EndsOn >= day).Select(d => d.FromUser).Distinct().ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> DelegatesOfAsync(Guid userId, DateOnly day, CancellationToken ct) =>
        await db.Delegations.AsNoTracking().Where(d => d.FromUser == userId && d.StartsOn <= day && d.EndsOn >= day).Select(d => d.ToUser).Distinct().ToListAsync(ct);
}
