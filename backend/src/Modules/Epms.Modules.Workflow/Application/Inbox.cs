using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Notifications;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Versions.Contracts;
using Epms.Modules.Workflow.Contracts;
using Epms.Modules.Workflow.Domain;
using Epms.Modules.Workflow.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Workflow.Application;

public sealed record Person(Guid Id, string NameEn, string? NameAr, string Initials, string AvatarColor, string? JobTitleEn, string? JobTitleAr);

public sealed record InboxTaskRow(Guid TaskId, string Code, Guid InstanceId, string DocumentCode, string? Label, string TitleEn, string TitleAr, bool FastTrack,
    string StepNameEn, string StepNameAr, int StepNo, int StepCount, string? ChangeClass, Person? Author, DateTimeOffset? DueAt, bool Mine, bool Paused,
    Person? DelegatedFrom);
public sealed record InboxKpis(int Pending, int DueSoon, int Overdue, double? AvgTurnaroundDays, double? PrevAvgTurnaroundDays, IReadOnlyList<double?> Spark);
public sealed record InboxTab(string Key, int Count);
public sealed record InboxResult(IReadOnlyList<InboxTaskRow> Items, InboxKpis Kpis, IReadOnlyList<InboxTab> Tabs, IReadOnlyList<InboxRow>? Extra);

public sealed record TrackerTask(Guid TaskId, string Code, Person? Assignee, Person? DelegatedFrom, string Status, string? Decision, DateTimeOffset? DecidedAt,
    string? Comment, bool SodDisabled, int EscalationLevel, DateTimeOffset? DueAt, DateTimeOffset CreatedAt, string? DecidedRole, string? EndReason, string? Hash);
public sealed record TrackerUnit(string NodeId, string NameEn, string NameAr, IReadOnlyList<TrackerTask> Tasks);
public sealed record TrackerStep(int Seq, string NodeId, string Kind, string NameEn, string NameAr, string Status, bool? Outcome, string Rule, int? QuorumN,
    DateTimeOffset? StartedAt, DateTimeOffset? DueAt, DateTimeOffset? CompletedAt, IReadOnlyList<TrackerUnit> Units);
public sealed record CommentView(Guid Id, Person? Author, string Body, string? ClauseKey, IReadOnlyList<Guid> Mentions, DateTimeOffset CreatedAt);

public sealed record SubjectView(string Kind, Guid SubjectId, Guid? DocumentId, string DisplayId, string TitleEn, string TitleAr, string? Label, string? ChangeClass,
    string? SummaryEn, string? SummaryAr, string? WhatChangedEn, string? WhatChangedAr, bool WhatChangedAiSourced, bool WhatChangedConfirmed, Guid? CompareWithId,
    string? CompareWithLabel, string MasterLanguage, IReadOnlyList<string> Languages, string? Classification, DiffSummary? Diff);

public sealed record TaskView(Guid TaskId, string Code, string Status, string? Decision, DateTimeOffset? DueAt, Person? Assignee, Person? DelegatedFrom, bool Mine,
    bool CanDecide, bool ReadOnly, bool SodBlocked, bool SodPolicyOn, bool CanAdmin, bool IsAuthor, Guid InstanceId, string InstanceStatus, bool FastTrack,
    string? Justification, DateTimeOffset StartedAt, Person? StartedBy, string TemplateNameEn, string TemplateNameAr, int TemplateVersion, int StepNo, int StepCount,
    string StepNameEn, string StepNameAr, DateOnly? PlannedEffectiveDate, SubjectView Subject, IReadOnlyList<TrackerStep> Steps, IReadOnlyList<CommentView> Comments,
    IReadOnlyList<string> Languages);

public sealed record CommentRequest(string Body, string? ClauseKey, List<Guid>? Mentions, string? TaskCode);

public sealed record ContentClause(string StableKey, string Number, string Text, bool Heading);

/// <summary>
/// The reviewer's side (WF-07, WF-10): approvals inbox with KPIs, the task screen (subject, tracker, comments), redline and full text of the version,
/// comments with mentions. Who may open a task: its assignee, anyone else on the instance, the author and editors (they see the SoD lock),
/// config.documents, and read-only wf.review_approve (all) or audit.view. Anyone else gets 404.
/// </summary>
internal sealed class InboxService(WfDbContext db, IUnitOfWork uow, ICurrentUser me, IPermissionService permissions, IUserDirectory users, IVersionQueries versions,
    IDocumentCatalogue docs, IVersionDiff diff, IClauseReader clauses, IVersionContentSource content, ISeparationOfDuties sod, IClock clock,
    IEnumerable<IApprovalInboxSource> sources, INotifier notifier, IAuditWriter audit)
{
    private Guid Me() => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");
    private bool SeesAll => permissions.HasAnyScope(WfPermissions.ReviewApprove, "all");

    internal static Person? ToPerson(UserSummary? u) => u is null ? null : new Person(u.Id, u.NameEn, u.NameAr, u.Initials, u.AvatarColor, u.JobTitleEn, u.JobTitleAr);

    private async Task<Dictionary<Guid, Person>> PeopleAsync(IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var list = ids.Where(x => x is not null).Select(x => x!.Value).Distinct().ToList();
        return (await users.GetManyAsync(list, ct)).ToDictionary(u => u.Id, u => ToPerson(u)!);
    }

    public async Task<int> CountAsync(CancellationToken ct)
    {
        var actor = Me();
        return await (from t in db.Tasks.AsNoTracking()
                      join i in db.Instances.AsNoTracking() on t.InstanceId equals i.Id
                      where t.AssigneeId == actor && t.Status == TaskStatuses.Open && i.Status == InstanceStatuses.Running
                      select t.Id).CountAsync(ct);
    }

    public async Task<InboxResult> MineAsync(string? kind, CancellationToken ct)
    {
        var actor = Me();
        var tabs = new List<InboxTab>();
        List<InboxRow>? extra = null;
        var items = new List<InboxTaskRow>();
        if (permissions.Has(WfPermissions.ReviewApprove) || await db.Tasks.AnyAsync(t => t.AssigneeId == actor && t.Status == TaskStatuses.Open, ct))
        {
            var seesAll = SeesAll;
            var rows = await (from t in db.Tasks.AsNoTracking()
                              join i in db.Instances.AsNoTracking() on t.InstanceId equals i.Id
                              join r in db.StepRuns.AsNoTracking() on t.StepRunId equals r.Id
                              where t.Status == TaskStatuses.Open && (i.Status == InstanceStatuses.Running || i.Status == InstanceStatuses.InfoRequested)
                                    && i.SubjectKind == SubjectKinds.DocumentVersion && (t.AssigneeId == actor || seesAll)
                              select new { t, i, r }).ToListAsync(ct);
            var instanceIds = rows.Select(x => x.i.Id).Distinct().ToList();
            var stages = await db.StepRuns.AsNoTracking().Where(r => instanceIds.Contains(r.InstanceId) && r.Kind != NodeKinds.Condition)
                .Select(r => new { r.InstanceId, r.Seq }).ToListAsync(ct);
            var versionInfo = new Dictionary<Guid, DocumentVersionInfo>();
            foreach (var vid in rows.Select(x => x.i.SubjectId).Distinct()) if (await versions.GetAsync(vid, ct) is { } v) versionInfo[vid] = v;
            var documents = (await docs.GetManyAsync(versionInfo.Values.Select(v => v.DocumentId).Distinct().ToList(), ct)).ToDictionary(d => d.Id);
            var people = await PeopleAsync(rows.Select(x => (Guid?)x.i.StartedBy).Concat(rows.Select(x => x.t.DelegatedFrom)), ct);
            foreach (var x in rows)
            {
                if (!versionInfo.TryGetValue(x.i.SubjectId, out var v) || !documents.TryGetValue(v.DocumentId, out var d)) continue;
                var seqs = stages.Where(s => s.InstanceId == x.i.Id).Select(s => s.Seq).OrderBy(s => s).ToList();
                items.Add(new InboxTaskRow(x.t.Id, x.t.Code, x.i.Id, d.Code, v.DisplayLabel, d.Title("en"), d.Title("ar"), x.i.FastTrack, x.r.NameEn, x.r.NameAr,
                    seqs.IndexOf(x.r.Seq) + 1, seqs.Count, v.ChangeClass, people.GetValueOrDefault(x.i.StartedBy), x.t.DueAt, x.t.AssigneeId == actor,
                    x.i.Status == InstanceStatuses.InfoRequested, x.t.DelegatedFrom is { } f ? people.GetValueOrDefault(f) : null));
            }
            items = items.OrderBy(r => r.DueAt ?? DateTimeOffset.MaxValue).ThenBy(r => r.Code, StringComparer.Ordinal).ToList();
            tabs.Add(new InboxTab("documents", items.Count));
        }
        foreach (var source in sources)
        {
            var rows = await source.RowsForCurrentUserAsync(ct);
            if (rows is null) continue;
            tabs.Add(new InboxTab(source.TabKey, rows.Count));
            if (kind == source.TabKey) extra = rows.ToList();
        }
        return new InboxResult(items, await KpisAsync(actor, items, ct), tabs, extra);
    }

    private async Task<InboxKpis> KpisAsync(Guid actor, IReadOnlyList<InboxTaskRow> items, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var since = now.AddDays(-180);
        var decided = await db.Tasks.AsNoTracking().Where(t => t.DecidedBy == actor && t.DecidedAt >= since)
            .Select(t => new { t.CreatedAt, DecidedAt = t.DecidedAt!.Value }).ToListAsync(ct);
        double? Avg(IEnumerable<(DateTimeOffset C, DateTimeOffset D)> xs)
        {
            var l = xs.ToList();
            return l.Count == 0 ? null : Math.Round(l.Average(x => (x.D - x.C).TotalDays), 1);
        }
        var pairs = decided.Select(d => (d.CreatedAt, d.DecidedAt)).ToList();
        var spark = Enumerable.Range(0, 10).Select(w =>
        {
            var to = now.AddDays(-7 * (9 - w));
            return Avg(pairs.Where(p => p.DecidedAt <= to && p.DecidedAt > to.AddDays(-28)));
        }).ToList();
        var mine = items.Where(i => i.Mine).ToList();
        // "Pending decisions" includes other subject kinds' tasks (M14 exceptions).
        var other = await (from t in db.Tasks.AsNoTracking()
                           join i in db.Instances.AsNoTracking() on t.InstanceId equals i.Id
                           where t.AssigneeId == actor && t.Status == TaskStatuses.Open && i.Status == InstanceStatuses.Running
                                 && i.SubjectKind != SubjectKinds.DocumentVersion
                           select t.Id).CountAsync(ct);
        return new InboxKpis(mine.Count + other, mine.Count(i => i.DueAt is { } d && d >= now && d <= now.AddDays(2)), mine.Count(i => i.DueAt is { } d && d < now),
            Avg(pairs.Where(p => p.DecidedAt > now.AddDays(-90))), Avg(pairs.Where(p => p.DecidedAt <= now.AddDays(-90))), spark);
    }

    // ── Task screen ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The task by id or code (WT-2291), if the caller may see it (else 404).</summary>
    internal async Task<(WfTask Task, Instance Instance)> VisibleAsync(string idOrCode, CancellationToken ct)
    {
        WfTask? task = null;
        if (Guid.TryParse(idOrCode, out var g)) task = await db.Tasks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == g, ct);
        else if (idOrCode.StartsWith("WT-", StringComparison.OrdinalIgnoreCase) && long.TryParse(idOrCode[3..], out var n))
            task = await db.Tasks.AsNoTracking().FirstOrDefaultAsync(t => t.Number == n, ct);
        if (task is null) throw new NotFoundException("task_not_found");
        var instance = await db.Instances.AsNoTracking().FirstAsync(i => i.Id == task.InstanceId, ct);
        if (!await CanViewAsync(instance, ct)) throw new NotFoundException("task_not_found");
        return (task, instance);
    }

    internal async Task<bool> CanViewAsync(Instance instance, CancellationToken ct)
    {
        var actor = Me();
        if (permissions.Has(WfPermissions.ConfigDocuments) || SeesAll || permissions.Has(WfPermissions.AuditView)) return true;
        if (instance.StartedBy == actor || instance.ConflictedUsers.Contains(actor)) return true;
        return await db.Tasks.AnyAsync(t => t.InstanceId == instance.Id && (t.AssigneeId == actor || t.DelegatedFrom == actor), ct);
    }

    public async Task<TaskView> GetAsync(string idOrCode, CancellationToken ct)
    {
        var (task, instance) = await VisibleAsync(idOrCode, ct);
        var actor = Me();
        var tv = await db.TemplateVersions.AsNoTracking().FirstAsync(v => v.Id == instance.TemplateVersionId, ct);
        var runs = await db.StepRuns.AsNoTracking().Where(r => r.InstanceId == instance.Id).OrderBy(r => r.Seq).ToListAsync(ct);
        var tasks = await db.Tasks.AsNoTracking().Where(t => t.InstanceId == instance.Id).OrderBy(t => t.CreatedAt).ThenBy(t => t.Number).ToListAsync(ct);
        var comments = await db.Comments.AsNoTracking().Where(c => c.InstanceId == instance.Id).OrderBy(c => c.CreatedAt).ToListAsync(ct);
        var people = await PeopleAsync(tasks.Select(t => (Guid?)t.AssigneeId).Concat(tasks.Select(t => t.DelegatedFrom)).Concat(comments.Select(c => (Guid?)c.AuthorId))
            .Append(instance.StartedBy), ct);

        var steps = runs.Select(r => new TrackerStep(r.Seq, r.NodeId, r.Kind, r.NameEn, r.NameAr, r.Status, r.Outcome, r.Rule, r.QuorumN, r.StartedAt, r.DueAt,
            r.CompletedAt, ApprovalEngine.Units(r).Select(u => new TrackerUnit(u.Id, u.NameEn, u.NameAr, tasks.Where(t => t.StepRunId == r.Id && t.UnitNodeId == u.Id)
                .Select(t => new TrackerTask(t.Id, t.Code, people.GetValueOrDefault(t.AssigneeId), t.DelegatedFrom is { } f ? people.GetValueOrDefault(f) : null,
                    t.Status, t.Decision, t.DecidedAt, t.Comment, t.SodDisabled, t.EscalationLevel, t.DueAt, t.CreatedAt, t.DecidedRole, t.EndReason, t.VersionHash)).ToList())).ToList())).ToList();
        var stageRuns = runs.Where(r => r.Kind != NodeKinds.Condition).ToList();
        var mineRun = runs.First(r => r.Id == task.StepRunId);
        var current = stageRuns.FirstOrDefault(r => r.Status is StepStatuses.Active or StepStatuses.Paused) ?? mineRun;

        var sodOn = await sod.PolicyEnabledAsync(ct);
        var conflicted = instance.ConflictedUsers.Contains(actor);
        var mine = task.AssigneeId == actor;
        var decidable = mine && task.Status == TaskStatuses.Open && instance.Status == InstanceStatuses.Running;
        // Only the assignee of an open task is "blocked": an author merely following the route sees it read-only.
        var sodBlocked = decidable && sodOn && conflicted;
        var canDecide = decidable && permissions.Has(WfPermissions.ApproveFor(instance.SubjectKind)) && !sodBlocked;
        var subject = await SubjectAsync(instance, ct);
        return new TaskView(task.Id, task.Code, task.Status, task.Decision, task.DueAt, people.GetValueOrDefault(task.AssigneeId),
            task.DelegatedFrom is { } df ? people.GetValueOrDefault(df) : null, mine, canDecide, !mine && !sodBlocked, sodBlocked, sodOn,
            permissions.Has(WfPermissions.ConfigDocuments), instance.StartedBy == actor || conflicted, instance.Id, instance.Status, instance.FastTrack,
            instance.FastTrackJustification, instance.StartedAt, people.GetValueOrDefault(instance.StartedBy), tv.NameEn, tv.NameAr, tv.Version,
            stageRuns.IndexOf(current) + 1, stageRuns.Count, current.NameEn, current.NameAr, instance.PlannedEffectiveDate, subject, steps,
            comments.Select(c => new CommentView(c.Id, people.GetValueOrDefault(c.AuthorId), c.Body, c.ClauseKey, c.Mentions, c.CreatedAt)).ToList(), subject.Languages);
    }

    private async Task<SubjectView> SubjectAsync(Instance instance, CancellationToken ct)
    {
        var v = await versions.GetAsync(instance.SubjectId, ct) ?? throw new NotFoundException("version_not_found");
        var d = await docs.GetAsync(v.DocumentId, ct) ?? throw new NotFoundException("document_not_found");
        var published = await versions.GetPublishedAsync(d.Id, ct);
        var compare = published is not null && published.Id != v.Id ? published : v.BasedOnVersionId is { } b ? await versions.GetAsync(b, ct) : null;
        DiffSummary? summary = null;
        if (compare is not null)
            try { summary = await diff.SummaryAsync(compare.Id, v.Id, d.MasterLanguage, ct); }
            catch (EpmsProblemException) { summary = null; }
        var languages = await content.GetLanguagesAsync(v.Id, ct);
        return new SubjectView(SubjectKinds.DocumentVersion, v.Id, d.Id, d.Code, d.Title("en"), d.Title("ar"), v.DisplayLabel, v.ChangeClass, v.ChangeSummaryEn,
            v.ChangeSummaryAr, v.WhatChangedEn, v.WhatChangedAr, v.WhatChangedAiSourced, v.WhatChangedConfirmed, compare?.Id, compare?.DisplayLabel, d.MasterLanguage,
            languages, d.Classification, summary);
    }

    /// <summary>Redline against the version in force (or the one it was based on), clause by clause (M05 IVersionDiff).</summary>
    public async Task<VersionComparison?> RedlineAsync(string idOrCode, string? lang, CancellationToken ct)
    {
        var (_, instance) = await VisibleAsync(idOrCode, ct);
        var subject = await SubjectAsync(instance, ct);
        if (subject.CompareWithId is not { } a) return null;
        return await diff.CompareAsync(a, instance.SubjectId, Lang(lang, subject), ct);
    }

    public async Task<IReadOnlyList<ContentClause>> FullTextAsync(string idOrCode, string? lang, CancellationToken ct)
    {
        var (_, instance) = await VisibleAsync(idOrCode, ct);
        var subject = await SubjectAsync(instance, ct);
        return (await clauses.GetClausesAsync(instance.SubjectId, Lang(lang, subject), ct)).OrderBy(c => c.Order)
            .Select(c => new ContentClause(c.StableKey, c.Number, c.Text, c.Heading)).ToList();
    }

    private static string Lang(string? lang, SubjectView s) => lang is "en" or "ar" ? lang : s.MasterLanguage;

    // ── Comments ─────────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<CommentView>> CommentsAsync(Guid instanceId, CancellationToken ct)
    {
        var instance = await db.Instances.AsNoTracking().FirstOrDefaultAsync(i => i.Id == instanceId, ct) ?? throw new NotFoundException("instance_not_found");
        if (!await CanViewAsync(instance, ct)) throw new NotFoundException("instance_not_found");
        var list = await db.Comments.AsNoTracking().Where(c => c.InstanceId == instanceId).OrderBy(c => c.CreatedAt).ToListAsync(ct);
        var people = await PeopleAsync(list.Select(c => (Guid?)c.AuthorId), ct);
        return list.Select(c => new CommentView(c.Id, people.GetValueOrDefault(c.AuthorId), c.Body, c.ClauseKey, c.Mentions, c.CreatedAt)).ToList();
    }

    /// <summary>Participants comment; each @mention raises <c>mention.created</c> (M07) with a link back to the task.</summary>
    public async Task<CommentView> AddCommentAsync(Guid instanceId, CommentRequest body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.Body)) throw new EpmsProblemException(422, "body_required");
        if (body.Body.Length > 4000) throw new EpmsProblemException(422, "comment_too_long");
        var actor = Me();
        var instance = await db.Instances.AsNoTracking().FirstOrDefaultAsync(i => i.Id == instanceId, ct) ?? throw new NotFoundException("instance_not_found");
        if (!await CanViewAsync(instance, ct)) throw new NotFoundException("instance_not_found");
        var mentioned = (await users.GetManyAsync((body.Mentions ?? []).Distinct().Where(m => m != actor).ToList(), ct)).Where(u => u.Status == "active").Select(u => u.Id).ToList();
        var v = await versions.GetAsync(instance.SubjectId, ct) ?? throw new NotFoundException("version_not_found");
        var d = await docs.GetAsync(v.DocumentId, ct) ?? throw new NotFoundException("document_not_found");
        var taskCode = body.TaskCode ?? await db.Tasks.AsNoTracking().Where(t => t.InstanceId == instanceId).OrderByDescending(t => t.CreatedAt)
            .Select(t => "WT-" + t.Number).FirstAsync(ct);
        var c = new WfComment
        {
            Id = Guid.CreateVersion7(), InstanceId = instanceId, AuthorId = actor, Body = body.Body.Trim(), ClauseKey = string.IsNullOrWhiteSpace(body.ClauseKey) ? null : body.ClauseKey.Trim(),
            Mentions = mentioned.ToArray(), CreatedAt = clock.UtcNow,
        };
        await uow.ExecuteAsync(async x =>
        {
            db.Comments.Add(c);
            audit.Record("wf.comment.added", "wf.instance", instanceId.ToString(), null, new { comment = c.Id, mentions = mentioned.Count, clause = c.ClauseKey });
            if (mentioned.Count > 0)
                await notifier.RaiseAsync(new NotificationRequest("mention.created", mentioned, new NotificationObject("document", d.Code, $"approval:{taskCode}"),
                    new Dictionary<string, string> { ["actor.name"] = me.DisplayName ?? "", ["clause.number"] = c.ClauseKey ?? "" }, $"wf-comment:{c.Id:N}"), x);
        }, ct);
        var author = await users.GetAsync(actor, ct);
        return new CommentView(c.Id, ToPerson(author), c.Body, c.ClauseKey, c.Mentions, c.CreatedAt);
    }

    /// <summary>People the caller may delegate a task to: active approvers who aren't authors/editors while SoD is on (the API checks again).</summary>
    public async Task<IReadOnlyList<Person>> EligibleDelegatesAsync(string idOrCode, AssigneeResolver resolver, CancellationToken ct)
    {
        var (task, instance) = await VisibleAsync(idOrCode, ct);
        var approvers = await resolver.ApproversAsync(ct);
        var sodOn = await resolver.SodOnAsync(ct);
        var ids = approvers.Keys.Where(id => id != task.AssigneeId && !(sodOn && instance.ConflictedUsers.Contains(id))).ToList();
        return (await users.GetManyAsync(ids, ct)).Where(u => u.Status == "active").OrderBy(u => u.NameEn).Select(u => ToPerson(u)!).ToList();
    }
}
