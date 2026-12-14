using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Workflow.Contracts;
using Epms.Modules.Workflow.Domain;
using Epms.Modules.Workflow.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Workflow.Application;

/// <summary>
/// The approval engine (M08 §5). Every public operation runs in one unit of work: rows, audit, outbox events and notifications commit together.
/// Concurrent decisions on one instance are serialised by locking the instance row.
/// </summary>
internal sealed class ApprovalEngine(WfDbContext db, IUnitOfWork uow, IEnumerable<IApprovalSubject> subjects, AssigneeResolver resolver, ITenantCalendar calendar,
    IClock clock, ICurrentUser me, IPermissionService permissions, IAuditWriter audit, IOutbox outbox, WfNotifier notify, ISeparationOfDuties sod,
    IUserDirectory users) : IApprovalEngine, IApprovalSeeding
{
    public const int MinJustification = 20;

    internal IApprovalSubject Subject(string kind) =>
        subjects.FirstOrDefault(s => s.Kind == kind) ?? throw new EpmsProblemException(422, "unknown_subject_kind");

    private Guid Me() => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");
    private Guid? MeOrNull() => Guid.TryParse(me.UserId, out var id) ? id : null;

    // ── Start ─────────────────────────────────────────────────────────────────────────────────────────────────────

    public Task<StartedInstance> StartAsync(string subjectKind, Guid subjectId, StartOptions options, CancellationToken ct) =>
        uow.ExecuteAsync(c => StartCoreAsync(subjectKind, subjectId, options, null, null, c), ct);

    internal async Task<StartedInstance> StartCoreAsync(string kind, Guid subjectId, StartOptions options, DateOnly? plannedEffective, Guid? previousInstanceId,
        CancellationToken ct)
    {
        var subject = Subject(kind);
        var facts = await subject.GetFactsAsync(subjectId, ct) ?? throw new NotFoundException("subject_not_found");
        if (options.FastTrack && (options.Justification?.Trim().Length ?? 0) < MinJustification) throw new EpmsProblemException(422, "justification_too_short");
        if (await db.Instances.AnyAsync(i => i.SubjectKind == kind && i.SubjectId == subjectId
                && (i.Status == InstanceStatuses.Running || i.Status == InstanceStatuses.InfoRequested), ct))
            throw new EpmsProblemException(409, "instance_exists");
        var (template, tv) = await SelectAsync(kind, facts, options.FastTrack, options.TemplateId, ct) ?? throw new EpmsProblemException(422, "no_workflow_configured");

        await calendar.GetAsync(ct); // warms the calendar cache for the synchronous working-day maths below
        var plan = Planner.Plan(WfGraph.Parse(tv.Graph), facts, options.FastTrack && !tv.FastTrack ? FastTrackExec(tv) : null, Independent(options.IndependentUnit));
        var now = clock.UtcNow;
        var instance = new Instance
        {
            Id = Guid.CreateVersion7(), TemplateVersionId = tv.Id, SubjectKind = kind, SubjectId = subjectId, SubjectHash = facts.Hash,
            Status = InstanceStatuses.Running, FastTrack = options.FastTrack, FastTrackJustification = options.FastTrack ? options.Justification!.Trim() : null,
            PlannedEffectiveDate = plannedEffective, StartedBy = MeOrNull() ?? facts.StartedBy, StartedAt = now,
            ConflictedUsers = facts.ConflictedUserIds.ToArray(), RestartedFromNode = options.RestartFromNodeId, PreviousInstanceId = previousInstanceId,
        };
        db.Instances.Add(instance);

        var startIndex = options.RestartFromNodeId is { } restart ? Math.Max(0, plan.Stages.ToList().FindIndex(s => s.NodeId == restart)) : 0;
        var runs = BuildRuns(instance, plan, startIndex, now);
        db.StepRuns.AddRange(runs);
        audit.Record("wf.instance.started", "wf.instance", instance.Id.ToString(), null, new
        {
            subjectKind = kind, subject = facts.DisplayId, template = template.Key, templateVersion = tv.Version, fastTrack = instance.FastTrack,
            hash = facts.Hash, restartFrom = options.RestartFromNodeId,
        });
        outbox.Publish(new InstanceStarted(instance.Id, kind, subjectId, tv.Id, instance.FastTrack));

        var first = runs.FirstOrDefault(r => r.Kind != NodeKinds.Condition && r.Status == StepStatuses.Pending);
        var assignees = new List<Guid>();
        if (first is null) await CompleteAsync(instance, facts, ct);
        else assignees.AddRange((await ActivateAsync(instance, first, facts, template.Id, ct)).Select(t => t.AssigneeId));
        return new StartedInstance(instance.Id, tv.Id, template.NameEn, assignees);
    }

    internal static List<StepRun> BuildRuns(Instance instance, RoutePlan plan, int startIndex, DateTimeOffset now)
    {
        var runs = new List<StepRun>();
        var seq = 0;
        void AddConditions(int before)
        {
            foreach (var c in plan.Conditions.Where(c => c.BeforeStage == before))
                runs.Add(new StepRun
                {
                    Id = Guid.CreateVersion7(), InstanceId = instance.Id, Seq = seq++, NodeId = c.NodeId, Kind = NodeKinds.Condition, NameEn = c.NameEn,
                    NameAr = c.NameAr, Rule = Rules.Any, Units = "[]", Status = before < startIndex ? StepStatuses.Skipped : StepStatuses.Completed,
                    Outcome = c.Outcome, StartedAt = now, CompletedAt = now,
                });
        }
        for (var i = 0; i < plan.Stages.Count; i++)
        {
            AddConditions(i);
            var s = plan.Stages[i];
            runs.Add(new StepRun
            {
                Id = Guid.CreateVersion7(), InstanceId = instance.Id, Seq = seq++, NodeId = s.NodeId, Kind = s.Kind, NameEn = s.NameEn, NameAr = s.NameAr,
                Rule = s.Rule, QuorumN = s.QuorumN, Units = JsonSerializer.Serialize(s.Units, WfGraph.Json),
                Status = i < startIndex ? StepStatuses.Skipped : StepStatuses.Pending,
            });
        }
        AddConditions(plan.Stages.Count);
        return runs;
    }

    /// <summary>First active template of the kind whose current version's selector matches (or the given template), by priority then specificity.</summary>
    internal async Task<(WfTemplate Template, TemplateVersion Version)?> SelectAsync(string kind, SubjectFacts facts, bool fastTrack, Guid? templateId,
        CancellationToken ct)
    {
        var candidates = await (from t in db.Templates.AsNoTracking()
                                join v in db.TemplateVersions.AsNoTracking() on new { Id = t.Id, V = t.CurrentVersion } equals new { Id = v.TemplateId, V = v.Version }
                                where t.SubjectKind == kind && t.Status == TemplateStatuses.Active && (templateId == null || t.Id == templateId)
                                select new { t, v }).ToListAsync(ct);
        var match = candidates
            .Select(x => new { x.t, x.v, sel = Selector.Parse(x.v.Selector) })
            .Where(x => templateId is not null || x.sel.Matches(facts, fastTrack))
            .OrderBy(x => x.t.Priority).ThenByDescending(x => x.sel.Specificity).ThenBy(x => x.t.Key, StringComparer.Ordinal)
            .FirstOrDefault();
        return match is null ? null : (match.t, match.v);
    }

    /// <summary>The independent step M14 appends when the manager would approve alone (BR-09): the head of the unit, never the requester.</summary>
    internal static WfNode? Independent(string? unit) => string.IsNullOrWhiteSpace(unit) ? null : new WfNode
    {
        Id = "independent_review", Kind = NodeKinds.Step, NameEn = "Independent review", NameAr = "مراجعة مستقلة",
        Assignee = new AssigneeSpec(AssigneeTypes.Head, Unit: unit), Fallback = new AssigneeSpec(AssigneeTypes.Head, Unit: "EXE"), SlaDays = 3, EscalateAfterDays = 2,
    };

    public async Task<IReadOnlyList<RouteStepPreview>> PreviewAsync(string subjectKind, Guid subjectId, Guid? templateId, CancellationToken ct, string? independentUnit = null)
    {
        var facts = await Subject(subjectKind).GetFactsAsync(subjectId, ct) ?? throw new NotFoundException("subject_not_found");
        var (template, tv) = await SelectAsync(subjectKind, facts, false, templateId, ct) ?? throw new EpmsProblemException(422, "no_workflow_configured");
        await calendar.GetAsync(ct);
        var plan = Planner.Plan(WfGraph.Parse(tv.Graph), facts, null, Independent(independentUnit));
        var result = new List<RouteStepPreview>();
        foreach (var stage in plan.Stages)
        {
            var people = new List<Guid>();
            var unassignable = false;
            foreach (var unit in stage.Units)
            {
                var res = await resolver.ResolveAsync(unit, facts, facts.ConflictedUserIds, template.Id, calendar.Today, ct);
                people.AddRange(res.Assignees.Select(a => a.UserId));
                unassignable |= res.Unassignable;
            }
            result.Add(new RouteStepPreview(stage.NodeId, stage.NameEn, stage.NameAr, people.Distinct().ToList(), unassignable));
        }
        return result;
    }

    /// <summary>The executive step appended on fast-track (WF-08): the version's own node, else the executive office head.</summary>
    internal static WfNode FastTrackExec(TemplateVersion tv) =>
        tv.FastTrackExec is { Length: > 2 } json ? JsonSerializer.Deserialize<WfNode>(json, WfGraph.Json)! with { Id = "fast_track_exec" }
            : new WfNode
            {
                Id = "fast_track_exec", Kind = NodeKinds.Step, NameEn = "Executive approval", NameAr = "الاعتماد التنفيذي",
                Assignee = new AssigneeSpec(AssigneeTypes.Head, Unit: "EXE"), SlaDays = 2, EscalateAfterDays = 1,
            };

    internal static IReadOnlyList<WfNode> Units(StepRun run) => JsonSerializer.Deserialize<List<WfNode>>(run.Units, WfGraph.Json) ?? [];

    private async Task<Guid> TemplateIdOfAsync(Instance instance, CancellationToken ct) =>
        await db.TemplateVersions.AsNoTracking().Where(v => v.Id == instance.TemplateVersionId).Select(v => v.TemplateId).FirstAsync(ct);

    /// <summary>Starts a stage: resolves each unit's people and creates their tasks with due dates in working days.</summary>
    internal async Task<List<WfTask>> ActivateAsync(Instance instance, StepRun run, SubjectFacts facts, Guid templateId, CancellationToken ct)
    {
        await calendar.GetAsync(ct);
        var today = calendar.Today;
        var tz = calendar.TimeZone;
        var now = clock.UtcNow;
        var units = Units(run);
        run.Status = StepStatuses.Active;
        run.StartedAt = now;
        run.DueAt = SlaMath.EndOfDay(SlaMath.DueDay(today, units.Max(u => u.SlaDays), calendar.IsWorkingDay), tz);
        var created = new List<WfTask>();
        foreach (var unit in units)
        {
            var res = await resolver.ResolveAsync(unit, facts, instance.ConflictedUsers, templateId, today, ct);
            var due = SlaMath.EndOfDay(SlaMath.DueDay(today, unit.SlaDays, calendar.IsWorkingDay), tz);
            foreach (var a in res.Assignees)
                created.Add(new WfTask
                {
                    Id = Guid.CreateVersion7(), Number = await db.NextTaskNumberAsync(ct), InstanceId = instance.Id, StepRunId = run.Id, UnitNodeId = unit.Id,
                    AssigneeId = a.UserId, AssigneeSource = a.Source, DelegatedFrom = a.DelegatedFrom, Status = TaskStatuses.Open, CreatedAt = now, DueAt = due,
                });
            if (res.RemovedBySod.Count > 0)
                audit.Record("wf.sod.excluded", "wf.instance", instance.Id.ToString(), null, new { step = unit.Id, users = res.RemovedBySod.Distinct() });
            if (res.Unassignable)
            {
                audit.Record("wf.step.unassignable", "wf.instance", instance.Id.ToString(), null, new { step = unit.Id });
                await notify.RaiseAsync("workflow.unassignable", res.Assignees.Select(a => a.UserId), facts, null,
                    l => new() { ["step"] = l == "ar" ? unit.NameAr : unit.NameEn }, $"wf:{instance.Id:N}:{unit.Id}:unassignable", ct);
            }
        }
        if (created.Count == 0) throw new EpmsProblemException(422, "no_eligible_assignee", detail: run.NodeId);
        db.Tasks.AddRange(created);
        foreach (var t in created) outbox.Publish(new TaskAssigned(t.Id, instance.Id, t.AssigneeId, t.DelegatedFrom, t.DueAt));
        foreach (var t in created) await NotifyAssignedAsync(t, run, facts, ct);
        return created;

    }

    private async Task NotifyAssignedAsync(WfTask t, StepRun run, SubjectFacts facts, CancellationToken ct)
    {
        // The subject grants access first (documents: the assignee joins the reviewers), so the notification is not redacted.
        await Subject(facts.Kind).OnAssignedAsync(facts.SubjectId, [t.AssigneeId], ct);
        await notify.RaiseAsync("workflow.task.assigned", [t.AssigneeId], facts, t.Code,
            l => new() { ["step"] = WfNotifier.Step(run, l), ["due_date"] = notify.Date(t.DueAt, l) }, $"task:{t.Id:N}:assigned", ct);
    }

    // ── Decide ────────────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<DecisionResult> DecideAsync(Guid taskId, string decision, string? comment, CancellationToken ct)
    {
        if (!Decisions.All.Contains(decision)) throw new EpmsProblemException(422, "invalid_decision");
        if (Decisions.NeedsComment(decision) && string.IsNullOrWhiteSpace(comment)) throw new EpmsProblemException(422, "comment_required");
        if (comment is { Length: > 4000 }) throw new EpmsProblemException(422, "comment_too_long");
        var actor = Me();
        try
        {
            return await uow.ExecuteAsync(async c =>
            {
                var instanceId = await db.Tasks.AsNoTracking().Where(t => t.Id == taskId).Select(t => (Guid?)t.InstanceId).FirstOrDefaultAsync(c)
                    ?? throw new NotFoundException("task_not_found");
                var instance = await LockAsync(instanceId, c);
                var task = await db.Tasks.FirstAsync(t => t.Id == taskId, c);
                // A conflicted user (author, editor, exception requester) acting on someone else's task is a SoD attempt, not a mix-up.
                if (task.AssigneeId != actor && instance.ConflictedUsers.Contains(actor) && await sod.PolicyEnabledAsync(c))
                    throw new ForbiddenException("sod_violation");
                if (task.AssigneeId != actor) throw new ForbiddenException("not_assignee");
                if (task.Decision is not null) throw new EpmsProblemException(409, "already_decided");
                if (task.Status != TaskStatuses.Open) throw new EpmsProblemException(409, "task_closed");
                if (instance.Status == InstanceStatuses.InfoRequested) throw new EpmsProblemException(409, "instance_paused");
                if (instance.Status != InstanceStatuses.Running) throw new EpmsProblemException(409, "instance_closed");
                // Permissions, not roles: deciding needs the subject kind's approval permission now, whoever was assigned (SDC-23).
                if (!permissions.Has(WfPermissions.ApproveFor(instance.SubjectKind))) throw new ForbiddenException();
                // SoD (BR-02, BR-09, WF-09): M01 decides and audits; when the policy is off the decision is flagged.
                SodCheck check;
                var sodDisabled = instance.ConflictedUsers.Contains(actor);
                if (instance.SubjectKind == SubjectKinds.Exception && instance.ConflictedUsers.Length > 0)
                {
                    // The requester's direct manager may decide only when someone else is in the chain (an earlier or later step).
                    var others = await db.Tasks.AnyAsync(t => t.InstanceId == instance.Id && t.AssigneeId != actor
                            && t.Status != TaskStatuses.Cancelled && t.Status != TaskStatuses.Skipped, c)
                        || await db.StepRuns.AnyAsync(r => r.InstanceId == instance.Id && r.Kind != NodeKinds.Condition && r.Status == StepStatuses.Pending, c);
                    check = await sod.CheckCanApproveExceptionAsync(actor, instance.ConflictedUsers[0], others, c);
                    if (check.Allowed && !await sod.PolicyEnabledAsync(c))
                        sodDisabled = sodDisabled || (await users.GetAsync(instance.ConflictedUsers[0], c))?.ManagerId == actor;
                }
                else check = await sod.CheckCanApproveAsync(actor, instance.ConflictedUsers, c);
                if (!check.Allowed) throw new ForbiddenException("sod_violation");
                var subject = Subject(instance.SubjectKind);
                if (await subject.CurrentHashAsync(instance.SubjectId, c) != instance.SubjectHash) throw new EpmsProblemException(409, "subject_changed");

                var now = clock.UtcNow;
                task.Status = TaskStatuses.Decided;
                task.Decision = decision;
                task.Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
                task.DecidedAt = now;
                task.DecidedBy = actor;
                task.DecidedRole = me is CurrentUser cu && cu.RoleLabels.Count > 0 ? string.Join(", ", cu.RoleLabels) : string.Join(", ", me.RoleIds);
                task.VersionHash = instance.SubjectHash;
                task.SodDisabled = sodDisabled;
                audit.Record("wf.task.decided", "wf.task", task.Code, null, new
                {
                    instance = instance.Id, decision, hash = task.VersionHash, sodDisabled, role = task.DecidedRole, comment = task.Comment is not null,
                });
                outbox.Publish(new TaskDecided(task.Id, instance.Id, decision, actor, sodDisabled));

                var facts = await subject.GetFactsAsync(instance.SubjectId, c) ?? throw new NotFoundException("subject_not_found");
                var run = await db.StepRuns.FirstAsync(r => r.Id == task.StepRunId, c);
                var (actorEn, actorAr) = (await notify.NameAsync(actor, "en", c), await notify.NameAsync(actor, "ar", c));
                Dictionary<string, string> Who(string l) => new() { ["actor.name"] = l == "ar" ? actorAr : actorEn, ["decision"] = WfNotifier.DecisionWord(decision, l) };
                var author = instance.StartedBy;

                switch (decision)
                {
                    case Decisions.Reject:
                        await CloseAsync(instance, InstanceStatuses.Rejected, "rejected", c);
                        outbox.Publish(new InstanceRejected(instance.Id, instance.SubjectKind, instance.SubjectId));
                        await notify.RaiseAsync("workflow.decision_recorded", [author], facts, task.Code, Who, $"task:{task.Id:N}:decided", c);
                        break;
                    case Decisions.Return:
                        var restart = await RestartNodeAsync(instance, run, c);
                        await CloseAsync(instance, InstanceStatuses.Returned, "returned", c);
                        instance.EndReason = restart;
                        outbox.Publish(new InstanceReturned(instance.Id, instance.SubjectKind, instance.SubjectId, restart));
                        await notify.RaiseAsync("workflow.returned", [author], facts, task.Code, Who, $"task:{task.Id:N}:decided", c);
                        break;
                    case Decisions.Info:
                        instance.Status = InstanceStatuses.InfoRequested;
                        run.Status = StepStatuses.Paused;
                        run.PausedAt = now;
                        outbox.Publish(new InfoRequested(task.Id, instance.Id));
                        await notify.RaiseAsync("workflow.info_requested", [author], facts, task.Code, Who, $"task:{task.Id:N}:decided", c);
                        break;
                    default:
                        await notify.RaiseAsync("workflow.decision_recorded", [author], facts, task.Code, Who, $"task:{task.Id:N}:decided", c);
                        await AdvanceAsync(instance, run, facts, c);
                        break;
                }
                return new DecisionResult(task.Id, decision, instance.Status, sodDisabled);
            }, ct);
        }
        catch (ForbiddenException e) when (e.Code == "sod_violation" && !uow.InTransaction)
        {
            // The refused attempt is audited in its own transaction (the decision's was rolled back), BR-09.
            await uow.ExecuteAsync(_ =>
            {
                audit.Record("wf.decision.sod_refused", "wf.task", taskId.ToString(), null, new { actor, decision });
                return Task.CompletedTask;
            }, ct);
            throw;
        }
    }

    /// <summary>Seed only: records an approval by a named person at a past time (no caller checks) and advances the instance.</summary>
    async Task IApprovalSeeding.SeedApproveAsync(Guid instanceId, Guid userId, DateTimeOffset at, CancellationToken ct)
    {
        await db.SaveChangesAsync(ct); // the instance was just started in this transaction
        var task = await db.Tasks.FirstAsync(t => t.InstanceId == instanceId && t.AssigneeId == userId && t.Status == TaskStatuses.Open, ct);
        await SeedApproveAsync(task.Id, userId, at, null, ct);
        await db.SaveChangesAsync(ct);
    }

    internal async Task SeedApproveAsync(Guid taskId, Guid actor, DateTimeOffset at, string? comment, CancellationToken ct)
    {
        var task = await db.Tasks.FirstAsync(t => t.Id == taskId, ct);
        var instance = await db.Instances.FirstAsync(i => i.Id == task.InstanceId, ct);
        task.Status = TaskStatuses.Decided;
        task.Decision = Decisions.Approve;
        task.Comment = comment;
        task.DecidedAt = at;
        task.DecidedBy = actor;
        task.VersionHash = instance.SubjectHash;
        var run = await db.StepRuns.FirstAsync(r => r.Id == task.StepRunId, ct);
        var facts = await Subject(instance.SubjectKind).GetFactsAsync(instance.SubjectId, ct) ?? throw new NotFoundException("subject_not_found");
        await db.SaveChangesAsync(ct);
        await AdvanceAsync(instance, run, facts, ct);
        await db.SaveChangesAsync(ct);
    }

    private async Task<Instance> LockAsync(Guid instanceId, CancellationToken ct)
    {
        await db.Database.ExecuteSqlRawAsync("SELECT 1 FROM wf.instance WHERE id = {0} FOR UPDATE", [instanceId], ct);
        return await db.Instances.FirstOrDefaultAsync(i => i.Id == instanceId, ct) ?? throw new NotFoundException("instance_not_found");
    }

    /// <summary>BR-05: resubmission restarts from the first step, or from the returning step when the template says so.</summary>
    private async Task<string> RestartNodeAsync(Instance instance, StepRun run, CancellationToken ct)
    {
        var restartFrom = await db.TemplateVersions.AsNoTracking().Where(v => v.Id == instance.TemplateVersionId).Select(v => v.RestartFrom).FirstAsync(ct);
        if (restartFrom == RestartFrom.ReturningStep) return run.NodeId;
        return await db.StepRuns.AsNoTracking().Where(r => r.InstanceId == instance.Id && r.Kind != NodeKinds.Condition)
            .OrderBy(r => r.Seq).Select(r => r.NodeId).FirstAsync(ct);
    }

    /// <summary>After an approval: closes finished units and the stage, then starts the next stage or completes the instance.</summary>
    private async Task AdvanceAsync(Instance instance, StepRun run, SubjectFacts facts, CancellationToken ct)
    {
        var tasks = await db.Tasks.Where(t => t.StepRunId == run.Id).ToListAsync(ct);
        var units = Units(run);
        var done = units.Where(u => UnitDone(run, u, tasks)).Select(u => u.Id).ToHashSet();
        foreach (var t in tasks.Where(t => t.Status == TaskStatuses.Open && done.Contains(t.UnitNodeId)))
        {
            t.Status = TaskStatuses.Skipped; t.EndReason = "unit_complete";
        }
        var stageDone = run.Kind == NodeKinds.Parallel ? done.Count >= Planner.Needed(run.Rule, run.QuorumN, units.Count) : done.Count == units.Count;
        if (!stageDone) return;
        foreach (var t in tasks.Where(t => t.Status == TaskStatuses.Open)) { t.Status = TaskStatuses.Skipped; t.EndReason = "stage_complete"; }
        run.Status = StepStatuses.Completed;
        run.CompletedAt = clock.UtcNow;
        var next = await db.StepRuns.Where(r => r.InstanceId == instance.Id && r.Seq > run.Seq && r.Kind != NodeKinds.Condition && r.Status == StepStatuses.Pending)
            .OrderBy(r => r.Seq).FirstOrDefaultAsync(ct);
        if (next is null) await CompleteAsync(instance, facts, ct);
        else await ActivateAsync(instance, next, facts, await TemplateIdOfAsync(instance, ct), ct);
    }

    /// <summary>A unit (a step, or one branch of a parallel block) is done when enough distinct people approved: any 1, all, or quorum N.</summary>
    internal static bool UnitDone(StepRun run, WfNode unit, IReadOnlyCollection<WfTask> tasks)
    {
        var live = tasks.Where(t => t.UnitNodeId == unit.Id && t.Status is not (TaskStatuses.Reassigned or TaskStatuses.Cancelled)).ToList();
        var people = live.Select(t => t.AssigneeId).Distinct().Count();
        var approvals = live.Where(t => t.Decision == Decisions.Approve).Select(t => t.AssigneeId).Distinct().Count();
        var (rule, quorum) = run.Kind == NodeKinds.Parallel ? (unit.Rule, unit.QuorumN) : (run.Rule, run.QuorumN);
        return people > 0 && approvals >= Planner.Needed(rule, quorum, people);
    }

    private async Task CompleteAsync(Instance instance, SubjectFacts facts, CancellationToken ct)
    {
        instance.Status = InstanceStatuses.Approved;
        instance.EndedAt = clock.UtcNow;
        await Subject(instance.SubjectKind).OnApprovedAsync(instance.SubjectId, instance.Id, instance.SubjectHash, ct);
        audit.Record("wf.instance.approved", "wf.instance", instance.Id.ToString(), null, new { subject = facts.DisplayId, hash = instance.SubjectHash, instance.FastTrack });
        outbox.Publish(new InstanceApproved(instance.Id, instance.SubjectKind, instance.SubjectId, instance.FastTrack));
        var admins = (await users.ListByPermissionAsync(WfPermissions.ConfigDocuments, ct)).Select(u => u.Id);
        await notify.RaiseAsync("workflow.approved", admins.Append(instance.StartedBy), facts, null, _ => [], $"wf:{instance.Id:N}:approved", ct);
    }

    /// <summary>Ends an open instance: open tasks are skipped (or cancelled), stages closed, and the subject goes back to its editable state.</summary>
    private async Task CloseAsync(Instance instance, string status, string reason, CancellationToken ct)
    {
        instance.Status = status;
        instance.EndedAt = clock.UtcNow;
        instance.EndReason = reason;
        var taskStatus = status == InstanceStatuses.Cancelled ? TaskStatuses.Cancelled : TaskStatuses.Skipped;
        foreach (var t in await db.Tasks.Where(t => t.InstanceId == instance.Id && t.Status == TaskStatuses.Open).ToListAsync(ct))
        {
            t.Status = taskStatus; t.EndReason = reason;
        }
        foreach (var r in await db.StepRuns.Where(r => r.InstanceId == instance.Id && r.Status != StepStatuses.Completed && r.Status != StepStatuses.Skipped).ToListAsync(ct))
        {
            r.Status = r.Status is StepStatuses.Active or StepStatuses.Paused
                ? status switch { InstanceStatuses.Rejected => StepStatuses.Rejected, InstanceStatuses.Returned => StepStatuses.Returned, _ => StepStatuses.Cancelled }
                : StepStatuses.Cancelled;
            r.CompletedAt ??= clock.UtcNow;
        }
        await Subject(instance.SubjectKind).OnEndedAsync(instance.SubjectId, instance.Id, status, ct);
        audit.Record($"wf.instance.{status}", "wf.instance", instance.Id.ToString(), null, new { reason });
    }

    // ── Request information: the author's reply resumes the paused step with the SLA it had left ────────────────────

    public Task InfoReplyAsync(Guid instanceId, string body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body)) throw new EpmsProblemException(422, "body_required");
        var actor = Me();
        return uow.ExecuteAsync(async c =>
        {
            var instance = await LockAsync(instanceId, c);
            if (instance.Status != InstanceStatuses.InfoRequested) throw new EpmsProblemException(409, "not_waiting_for_info");
            if (instance.StartedBy != actor && !instance.ConflictedUsers.Contains(actor)) throw new ForbiddenException("not_author");
            var run = await db.StepRuns.FirstAsync(r => r.InstanceId == instance.Id && r.Status == StepStatuses.Paused, c);
            var asking = await db.Tasks.AsNoTracking().Where(t => t.StepRunId == run.Id && t.Decision == Decisions.Info)
                .OrderByDescending(t => t.DecidedAt).FirstAsync(c);
            await calendar.GetAsync(c);
            var tz = calendar.TimeZone;
            var today = calendar.Today;
            var pausedDay = SlaMath.LocalDay(run.PausedAt!.Value, tz);
            var pausedFor = SlaMath.WorkingDaysBetween(pausedDay, today, calendar.IsWorkingDay);
            var left = Math.Max(1, SlaMath.WorkingDaysBetween(pausedDay, SlaMath.LocalDay(asking.DueAt ?? run.PausedAt.Value, tz), calendar.IsWorkingDay));
            var now = clock.UtcNow;
            var resumed = new WfTask
            {
                Id = Guid.CreateVersion7(), Number = await db.NextTaskNumberAsync(c), InstanceId = instance.Id, StepRunId = run.Id, UnitNodeId = asking.UnitNodeId,
                AssigneeId = asking.AssigneeId, AssigneeSource = "info_reply", DelegatedFrom = asking.DelegatedFrom, Status = TaskStatuses.Open, CreatedAt = now,
                DueAt = SlaMath.EndOfDay(SlaMath.AddWorkingDays(today, left, calendar.IsWorkingDay), tz),
            };
            // The SLA clock was paused: the other open tasks of the step move by the working days spent waiting.
            if (pausedFor > 0)
                foreach (var t in await db.Tasks.Where(t => t.StepRunId == run.Id && t.Status == TaskStatuses.Open).ToListAsync(c))
                    if (t.DueAt is { } d) t.DueAt = SlaMath.EndOfDay(SlaMath.AddWorkingDays(SlaMath.LocalDay(d, tz), pausedFor, calendar.IsWorkingDay), tz);
            db.Tasks.Add(resumed);
            run.Status = StepStatuses.Active;
            run.PausedAt = null;
            if (run.DueAt is { } rd && resumed.DueAt > rd) run.DueAt = resumed.DueAt;
            instance.Status = InstanceStatuses.Running;
            db.Comments.Add(new WfComment { Id = Guid.CreateVersion7(), InstanceId = instance.Id, AuthorId = actor, Body = body.Trim(), CreatedAt = now });
            audit.Record("wf.instance.info_replied", "wf.instance", instance.Id.ToString(), null, new { task = resumed.Code, pausedWorkingDays = pausedFor });
            outbox.Publish(new TaskAssigned(resumed.Id, instance.Id, resumed.AssigneeId, resumed.DelegatedFrom, resumed.DueAt));
            var facts = await Subject(instance.SubjectKind).GetFactsAsync(instance.SubjectId, c) ?? throw new NotFoundException("subject_not_found");
            await NotifyAssignedAsync(resumed, run, facts, c);
        }, ct);
    }

    // ── Admin actions (WF-12) ─────────────────────────────────────────────────────────────────────────────────────

    public Task CancelAsync(Guid instanceId, string reason, CancellationToken ct)
    {
        permissions.Require(WfPermissions.ConfigDocuments);
        if (string.IsNullOrWhiteSpace(reason)) throw new EpmsProblemException(422, "reason_missing");
        return uow.ExecuteAsync(c => CancelCoreAsync(instanceId, reason.Trim(), MeOrNull(), c), ct);
    }

    public Task CancelForSubjectAsync(Guid instanceId, string reason, CancellationToken ct) =>
        uow.ExecuteAsync(async c =>
        {
            var instance = await LockAsync(instanceId, c);
            if (InstanceStatuses.IsOpen(instance.Status)) await CancelCoreAsync(instanceId, reason, MeOrNull(), c);
        }, ct);

    /// <summary>Cancel without the permission check (admin endpoint after its check, and the subject_changed safety net).</summary>
    internal async Task CancelCoreAsync(Guid instanceId, string reason, Guid? actor, CancellationToken ct)
    {
        var instance = await LockAsync(instanceId, ct);
        if (!InstanceStatuses.IsOpen(instance.Status)) throw new EpmsProblemException(409, "instance_closed");
        await CloseAsync(instance, InstanceStatuses.Cancelled, reason, ct);
        db.AdminActions.Add(new AdminAction { Id = Guid.CreateVersion7(), InstanceId = instance.Id, Action = "cancel", Reason = reason, ActorId = actor, At = clock.UtcNow });
        outbox.Publish(new InstanceCancelled(instance.Id, instance.SubjectKind, instance.SubjectId, reason));
    }

    public Task<WfTask> ReassignAsync(Guid taskId, Guid toUserId, string reason, CancellationToken ct)
    {
        permissions.Require(WfPermissions.ConfigDocuments);
        if (string.IsNullOrWhiteSpace(reason)) throw new EpmsProblemException(422, "reason_missing");
        return uow.ExecuteAsync(async c =>
        {
            var (instance, task) = await OpenTaskAsync(taskId, c);
            if (toUserId == task.AssigneeId || !await resolver.EligibleAsync(toUserId, instance.ConflictedUsers, c, instance.SubjectKind))
                throw new EpmsProblemException(422, "reassign_ineligible");
            var next = await MoveTaskAsync(instance, task, toUserId, "reassign", null, "reassigned", c);
            db.AdminActions.Add(new AdminAction
            {
                Id = Guid.CreateVersion7(), InstanceId = instance.Id, TaskId = task.Id, Action = "reassign", Reason = reason.Trim(), ActorId = MeOrNull(), At = clock.UtcNow,
            });
            audit.Record("wf.task.reassigned", "wf.task", task.Code, new { assignee = task.AssigneeId }, new { assignee = toUserId, task = next.Code, reason = reason.Trim() });
            return next;
        }, ct);
    }

    /// <summary>Ad-hoc delegation from the approval screen (IAM-08): the delegate must be eligible and, while SoD is on, not an author or editor.</summary>
    public Task<WfTask> DelegateTaskAsync(Guid taskId, Guid toUserId, string? note, CancellationToken ct)
    {
        var actor = Me();
        return uow.ExecuteAsync(async c =>
        {
            var (instance, task) = await OpenTaskAsync(taskId, c);
            if (task.AssigneeId != actor) throw new ForbiddenException("not_assignee");
            if (toUserId == actor || !await resolver.EligibleAsync(toUserId, instance.ConflictedUsers, c, instance.SubjectKind)) throw new EpmsProblemException(422, "delegate_ineligible");
            var next = await MoveTaskAsync(instance, task, toUserId, "delegation", actor, "delegated", c);
            audit.Record("wf.task.delegated", "wf.task", task.Code, new { assignee = actor }, new { assignee = toUserId, task = next.Code, note = note?.Trim() });
            return next;
        }, ct);
    }

    private async Task<(Instance, WfTask)> OpenTaskAsync(Guid taskId, CancellationToken ct)
    {
        var instanceId = await db.Tasks.AsNoTracking().Where(t => t.Id == taskId).Select(t => (Guid?)t.InstanceId).FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("task_not_found");
        var instance = await LockAsync(instanceId, ct);
        var task = await db.Tasks.FirstAsync(t => t.Id == taskId, ct);
        if (task.Status != TaskStatuses.Open) throw new EpmsProblemException(409, task.Decision is null ? "task_closed" : "already_decided");
        if (!InstanceStatuses.IsOpen(instance.Status)) throw new EpmsProblemException(409, "instance_closed");
        return (instance, task);
    }

    /// <summary>Closes a task and opens the same work for someone else (same step, branch and due date).</summary>
    internal async Task<WfTask> MoveTaskAsync(Instance instance, WfTask task, Guid toUserId, string source, Guid? delegatedFrom, string endReason, CancellationToken ct)
    {
        task.Status = TaskStatuses.Reassigned;
        task.EndReason = endReason;
        var next = new WfTask
        {
            Id = Guid.CreateVersion7(), Number = await db.NextTaskNumberAsync(ct), InstanceId = task.InstanceId, StepRunId = task.StepRunId, UnitNodeId = task.UnitNodeId,
            AssigneeId = toUserId, AssigneeSource = source, DelegatedFrom = delegatedFrom, Status = TaskStatuses.Open, CreatedAt = clock.UtcNow, DueAt = task.DueAt,
            EscalationLevel = task.EscalationLevel,
        };
        db.Tasks.Add(next);
        outbox.Publish(new TaskAssigned(next.Id, instance.Id, next.AssigneeId, next.DelegatedFrom, next.DueAt));
        var run = await db.StepRuns.AsNoTracking().FirstAsync(r => r.Id == task.StepRunId, ct);
        var facts = await Subject(instance.SubjectKind).GetFactsAsync(instance.SubjectId, ct) ?? throw new NotFoundException("subject_not_found");
        await NotifyAssignedAsync(next, run, facts, ct);
        return next;
    }

    // ── BR-18: people who leave ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>Moves a leaver's open tasks to the step's fallback (else the people who configure documents), audited with reason assignee_left.</summary>
    internal async Task<int> ReassignLeaverAsync(Guid userId, CancellationToken ct)
    {
        var open = await db.Tasks.AsNoTracking().Where(t => t.AssigneeId == userId && t.Status == TaskStatuses.Open).Select(t => t.Id).ToListAsync(ct);
        var moved = 0;
        foreach (var id in open)
        {
            var (instance, task) = await OpenTaskAsync(id, ct);
            var run = await db.StepRuns.AsNoTracking().FirstAsync(r => r.Id == task.StepRunId, ct);
            var unit = Units(run).First(u => u.Id == task.UnitNodeId);
            var facts = await Subject(instance.SubjectKind).GetFactsAsync(instance.SubjectId, ct) ?? throw new NotFoundException("subject_not_found");
            var target = await FallbackTargetAsync(unit, facts, instance, userId, ct);
            if (target is null) continue;
            var next = await MoveTaskAsync(instance, task, target.Value, "assignee_left", null, "assignee_left", ct);
            audit.Record("wf.task.reassigned", "wf.task", task.Code, new { assignee = userId }, new { assignee = target, task = next.Code, reason = "assignee_left" });
            moved++;
        }
        return moved;
    }

    private async Task<Guid?> FallbackTargetAsync(WfNode unit, SubjectFacts facts, Instance instance, Guid leaver, CancellationToken ct)
    {
        if (unit.Fallback is { IsComplete: true } fb)
            foreach (var p in await resolver.PeopleOfAsync(fb, facts, ct))
                if (p != leaver && await resolver.EligibleAsync(p, instance.ConflictedUsers, ct, instance.SubjectKind)) return p;
        var sodOn = await resolver.SodOnAsync(ct);
        return (await users.ListByPermissionAsync(WfPermissions.ConfigDocuments, ct)).Select(u => u.Id)
            .FirstOrDefault(id => id != leaver && !(sodOn && instance.ConflictedUsers.Contains(id))) is { } admin && admin != Guid.Empty ? admin : null;
    }
}
