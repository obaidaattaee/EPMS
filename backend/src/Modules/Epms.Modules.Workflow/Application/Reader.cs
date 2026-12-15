using Epms.Modules.Workflow.Contracts;
using Epms.Modules.Workflow.Domain;
using Epms.Modules.Workflow.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Workflow.Application;

/// <summary><see cref="IApprovalReader"/> for other modules (no permission filter: callers apply their own rules).</summary>
internal sealed class ApprovalReader(WfDbContext db) : IApprovalReader
{
    public async Task<ApprovalInstanceInfo?> LatestForSubjectAsync(string subjectKind, Guid subjectId, CancellationToken ct)
    {
        var i = await db.Instances.AsNoTracking().Where(x => x.SubjectKind == subjectKind && x.SubjectId == subjectId).OrderByDescending(x => x.StartedAt).FirstOrDefaultAsync(ct);
        if (i is null) return null;
        var runs = await db.StepRuns.AsNoTracking().Where(r => r.InstanceId == i.Id).ToDictionaryAsync(r => r.Id, ct);
        var tasks = await db.Tasks.AsNoTracking().Where(t => t.InstanceId == i.Id).OrderBy(t => t.CreatedAt).ToListAsync(ct);
        return new ApprovalInstanceInfo(i.Id, i.SubjectKind, i.SubjectId, i.Status, i.FastTrack, i.TemplateVersionId, i.StartedAt, i.EndedAt,
            tasks.Select(t => Map(t, runs[t.StepRunId])).ToList());
    }

    public async Task<IReadOnlyList<ApprovalTaskInfo>> PendingForUserAsync(Guid userId, CancellationToken ct)
    {
        var rows = await (from t in db.Tasks.AsNoTracking()
                          join i in db.Instances.AsNoTracking() on t.InstanceId equals i.Id
                          join r in db.StepRuns.AsNoTracking() on t.StepRunId equals r.Id
                          where t.AssigneeId == userId && t.Status == TaskStatuses.Open && i.Status == InstanceStatuses.Running
                          orderby t.DueAt
                          select new { t, r }).ToListAsync(ct);
        return rows.Select(x => Map(x.t, x.r)).ToList();
    }

    public async Task<IReadOnlyList<RouteStepInfo>> RouteAsync(Guid instanceId, CancellationToken ct)
    {
        var runs = await db.StepRuns.AsNoTracking().Where(r => r.InstanceId == instanceId && r.Kind != NodeKinds.Condition).OrderBy(r => r.Seq).ToListAsync(ct);
        var tasks = await db.Tasks.AsNoTracking().Where(t => t.InstanceId == instanceId).OrderBy(t => t.CreatedAt).ToListAsync(ct);
        return runs.Select(r => new RouteStepInfo(r.NodeId, r.NameEn, r.NameAr, r.Status,
            tasks.Where(t => t.StepRunId == r.Id).Select(t => Map(t, r)).ToList())).ToList();
    }

    public async Task<IReadOnlyList<ApprovalTemplateOption>> TemplatesAsync(string subjectKind, CancellationToken ct)
    {
        var templates = await db.Templates.AsNoTracking().Where(t => t.SubjectKind == subjectKind && t.Status == TemplateStatuses.Active)
            .OrderBy(t => t.Priority).ThenBy(t => t.NameEn).ToListAsync(ct);
        var ids = templates.Select(t => t.Id).ToList();
        var versions = await db.TemplateVersions.AsNoTracking().Where(v => ids.Contains(v.TemplateId)).ToListAsync(ct);
        return templates.Select(t =>
        {
            var v = versions.FirstOrDefault(x => x.TemplateId == t.Id && x.Version == t.CurrentVersion);
            var steps = v is null ? [] : Planner.Labels(WfGraph.Parse(v.Graph));
            return new ApprovalTemplateOption(t.Id, t.Key, t.NameEn, t.NameAr, steps);
        }).ToList();
    }

    public async Task<IReadOnlyList<ApprovalInstanceFact>> InstanceFactsAsync(Guid? instanceId, CancellationToken ct)
    {
        var q = db.Instances.AsNoTracking();
        if (instanceId is { } id) q = q.Where(i => i.Id == id);
        return await q.Select(i => new ApprovalInstanceFact(i.Id, i.SubjectKind, i.SubjectId, i.Status, i.FastTrack, i.StartedAt, i.EndedAt)).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<DecidedTaskFact>> DecidedTaskFactsAsync(Guid? instanceId, CancellationToken ct)
    {
        var q = from t in db.Tasks.AsNoTracking()
                join i in db.Instances.AsNoTracking() on t.InstanceId equals i.Id
                join r in db.StepRuns.AsNoTracking() on t.StepRunId equals r.Id
                where t.Decision != null && t.DecidedAt != null
                select new { t, i.SubjectKind, i.SubjectId, i.FastTrack, r.NameEn, r.NameAr };
        if (instanceId is { } id) q = q.Where(x => x.t.InstanceId == id);
        return (await q.ToListAsync(ct)).Select(x => new DecidedTaskFact(x.t.Id, x.t.InstanceId, x.SubjectKind, x.SubjectId, x.NameEn, x.NameAr, x.t.AssigneeId,
            x.t.CreatedAt, x.t.DecidedAt!.Value, x.t.DueAt, x.t.Decision!, x.t.SodDisabled, x.FastTrack)).ToList();
    }

    private static ApprovalTaskInfo Map(WfTask t, StepRun r) =>
        new(t.Id, t.Code, t.InstanceId, r.NameEn, r.NameAr, t.AssigneeId, t.DelegatedFrom, t.Status, t.DueAt, t.Decision, t.DecidedAt);
}

/// <summary>M04 reviewers (G-M04-2): an open task on a running instance for this version; the delegator counts only when asked (reading).</summary>
internal sealed class VersionReviewers(WfDbContext db) : Epms.Modules.Authoring.Contracts.IVersionReviewers
{
    public Task<bool> IsOpenReviewerAsync(Guid versionId, Guid userId, bool includeDelegators, CancellationToken ct) =>
        (from t in db.Tasks.AsNoTracking()
         join i in db.Instances.AsNoTracking() on t.InstanceId equals i.Id
         where i.SubjectKind == SubjectKinds.DocumentVersion && i.SubjectId == versionId && t.Status == TaskStatuses.Open
            && (t.AssigneeId == userId || (includeDelegators && t.DelegatedFrom == userId))
         select t.Id).AnyAsync(ct);
}
