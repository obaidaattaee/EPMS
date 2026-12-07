using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Time;
using Epms.Modules.Adm.Contracts;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Workflow.Contracts;
using Epms.Modules.Workflow.Domain;
using Epms.Modules.Workflow.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Workflow.Application;

public sealed record SlaSweepResult(int Checked, int Reminders, int Escalations);

/// <summary>
/// SLA sweep (WF-04, BR-17), hourly per tenant: for every open task of a running instance, the milestones that are due today or earlier
/// (reminder at due − 3 working days, reminder on the due day, escalation level L at due + N×L working days) are handled once each:
/// the milestone row is the idempotency key (<c>task:{id}:{milestone}</c>), so a retried run sends nothing twice (SDC-07).
/// </summary>
internal sealed class SlaSweepJob(WfDbContext db, IUnitOfWork uow, ITenantCalendar calendar, IClock clock, IUserDirectory users, IAuditWriter audit, IOutbox outbox,
    WfNotifier notify, IEnumerable<IApprovalSubject> subjects, ApprovalEngine engine) : ITenantJob
{
    public async Task RunAsync(TenantJobContext context, CancellationToken ct) => await SweepAsync(ct);

    public async Task<SlaSweepResult> SweepAsync(CancellationToken ct)
    {
        await calendar.GetAsync(ct);
        var today = calendar.Today;
        var tz = calendar.TimeZone;
        // Only tasks whose earliest milestone (due − 3 working days) has arrived: due day ≤ today + 3 working days (a cheap, index-friendly bound).
        var horizon = SlaMath.EndOfDay(SlaMath.AddWorkingDays(today, 3, calendar.IsWorkingDay), tz);
        var open = await (from t in db.Tasks.AsNoTracking()
                          join i in db.Instances.AsNoTracking() on t.InstanceId equals i.Id
                          where t.Status == TaskStatuses.Open && i.Status == InstanceStatuses.Running && t.DueAt != null && t.DueAt <= horizon
                          select new { t.Id, t.DueAt, t.StepRunId, t.UnitNodeId, t.AssigneeId }).ToListAsync(ct);
        if (open.Count == 0) return new SlaSweepResult(0, 0, 0);
        var ids = open.Select(o => o.Id).ToList();
        var done = new HashSet<(Guid, string)>();
        foreach (var chunk in ids.Chunk(5000))
            foreach (var m in await db.SlaMarks.AsNoTracking().Where(m => chunk.Contains(m.TaskId)).Select(m => new { m.TaskId, m.Milestone }).ToListAsync(ct))
                done.Add((m.TaskId, m.Milestone));
        var runIds = open.Select(o => o.StepRunId).Distinct().ToList();
        var units = new Dictionary<(Guid, string), WfNode>();
        foreach (var chunk in runIds.Chunk(5000))
            foreach (var r in await db.StepRuns.AsNoTracking().Where(r => chunk.Contains(r.Id)).ToListAsync(ct))
                foreach (var u in ApprovalEngine.Units(r)) units[(r.Id, u.Id)] = u;

        var due = new List<(Guid TaskId, SlaMath.Milestone M)>();
        foreach (var t in open)
        {
            var unit = units.GetValueOrDefault((t.StepRunId, t.UnitNodeId));
            var levels = unit?.Escalation switch
            {
                { Type: EscalationTargets.Role } => 1,
                { Type: EscalationTargets.Chain, Chain: { } chain } => chain.Count,
                _ => 3,
            };
            foreach (var m in SlaMath.Milestones(SlaMath.LocalDay(t.DueAt!.Value, tz), unit?.EscalateAfterDays, levels, calendar.IsWorkingDay))
                if (m.Day <= today && !done.Contains((t.Id, m.Key))) due.Add((t.Id, m));
        }
        var reminders = 0;
        var escalations = 0;
        // One transaction per task keeps a failure on one task from blocking the rest; the mark insert is the guard.
        foreach (var group in due.GroupBy(d => d.TaskId))
        {
            var r = await uow.ExecuteAsync(c => HandleAsync(group.Key, group.Select(g => g.M).OrderBy(m => m.Day).ThenBy(m => m.EscalationLevel).ToList(), c), ct);
            reminders += r.Reminders;
            escalations += r.Escalations;
        }
        return new SlaSweepResult(open.Count, reminders, escalations);
    }

    private async Task<(int Reminders, int Escalations)> HandleAsync(Guid taskId, IReadOnlyList<SlaMath.Milestone> milestones, CancellationToken ct)
    {
        var task = await db.Tasks.FirstAsync(t => t.Id == taskId, ct);
        if (task.Status != TaskStatuses.Open) return (0, 0);
        var instance = await db.Instances.AsNoTracking().FirstAsync(i => i.Id == task.InstanceId, ct);
        var run = await db.StepRuns.AsNoTracking().FirstAsync(r => r.Id == task.StepRunId, ct);
        var unit = ApprovalEngine.Units(run).FirstOrDefault(u => u.Id == task.UnitNodeId);
        var subject = subjects.First(s => s.Kind == instance.SubjectKind);
        var facts = await subject.GetFactsAsync(instance.SubjectId, ct);
        if (facts is null) return (0, 0);
        var now = clock.UtcNow;
        var (reminders, escalations) = (0, 0);
        // Only the latest reminder and the highest escalation level are sent when several fell due at once (a late first run).
        var lastReminder = milestones.LastOrDefault(m => m.EscalationLevel == 0);
        var topEscalation = milestones.LastOrDefault(m => m.EscalationLevel > 0);
        foreach (var m in milestones)
        {
            var inserted = await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO wf.sla_mark (tenant_id, task_id, milestone, at) VALUES ({0}, {1}, {2}, {3}) ON CONFLICT DO NOTHING",
                [instance.TenantId, task.Id, m.Key, now], ct);
            if (inserted == 0) continue;
            if (m.EscalationLevel == 0)
            {
                if (m != lastReminder) continue;
                task.RemindersSent++;
                reminders++;
                await notify.RaiseAsync("workflow.task.reminder", [task.AssigneeId], facts, task.Code,
                    l => new() { ["step"] = WfNotifier.Step(run, l), ["due_date"] = notify.Date(task.DueAt, l) }, $"task:{task.Id:N}:{m.Key}", ct);
                audit.Record("wf.task.reminded", "wf.task", task.Code, null, new { milestone = m.Key });
                continue;
            }
            if (m != topEscalation) continue;
            var targets = await EscalationTargetsAsync(task.AssigneeId, unit?.Escalation, m.EscalationLevel, ct);
            task.EscalationLevel = m.EscalationLevel;
            escalations++;
            var assigneeEn = await notify.NameAsync(task.AssigneeId, "en", ct);
            var assigneeAr = await notify.NameAsync(task.AssigneeId, "ar", ct);
            await notify.RaiseAsync("workflow.task.escalated", targets.Append(task.AssigneeId), facts, task.Code,
                l => new() { ["step"] = WfNotifier.Step(run, l), ["assignee.name"] = l == "ar" ? assigneeAr : assigneeEn }, $"task:{task.Id:N}:{m.Key}", ct);
            audit.Record("wf.task.escalated", "wf.task", task.Code, null, new { level = m.EscalationLevel, to = targets });
            outbox.Publish(new TaskEscalated(task.Id, instance.Id, m.EscalationLevel, targets));
            // Escalation reassigns only when the step says so (M08 §5).
            if (unit?.Escalation is { Reassign: true } && targets.FirstOrDefault() is var target && target != Guid.Empty && target != task.AssigneeId)
            {
                var tracked = await db.Instances.FirstAsync(i => i.Id == instance.Id, ct);
                await engine.MoveTaskAsync(tracked, task, target, "escalation", null, "escalated", ct);
            }
        }
        return (reminders, escalations);
    }

    /// <summary>Level 1: the assignee's manager (or the role's people, or the chain's first person); level L climbs the manager chain or the configured chain.</summary>
    internal async Task<IReadOnlyList<Guid>> EscalationTargetsAsync(Guid assignee, EscalationSpec? spec, int level, CancellationToken ct)
    {
        switch (spec?.Type ?? EscalationTargets.Manager)
        {
            case EscalationTargets.Role when spec!.RoleId is { } role:
                return (await users.ListByRoleAsync(role, ct)).Select(u => u.Id).Where(id => id != assignee).ToList();
            case EscalationTargets.Chain when spec!.Chain is { Count: > 0 } chain:
                return level <= chain.Count ? [chain[level - 1]] : [];
            default:
                var current = assignee;
                for (var i = 0; i < level; i++)
                {
                    var m = await users.GetManagerAsync(current, ct);
                    if (m is null || m.Id == current) return [];
                    current = m.Id;
                }
                return [current];
        }
    }
}
