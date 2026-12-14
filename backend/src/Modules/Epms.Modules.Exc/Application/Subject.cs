using Epms.Kernel.Flags;
using System.Security.Cryptography;
using System.Text;
using Epms.Kernel.Audit;
using Epms.Kernel.Events;
using Epms.Kernel.Tasks;
using Epms.Kernel.Time;
using Epms.Modules.Exc.Contracts;
using Epms.Modules.Exc.Domain;
using Epms.Modules.Exc.Infrastructure;
using Epms.Modules.Lib.Contracts;
using Epms.Modules.Workflow.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Exc.Application;

/// <summary>The routing rule table (EXC-02): the most specific rule wins, null when none matches (the engine's selectors decide).</summary>
internal static class RoutingRules
{
    public static async Task<Guid?> PickAsync(ExcDbContext db, string typeCode, string riskLevel, CancellationToken ct)
    {
        var rules = await db.RoutingRules.AsNoTracking().Where(r => r.RiskLevel == riskLevel).ToListAsync(ct);
        return Routing.Pick(rules.Select(r => new RoutingCandidate(r.Id, r.DocumentTypeCode, r.RiskLevel, r.WorkflowTemplateId, r.Priority)), typeCode, riskLevel)
            ?.TemplateId;
    }
}

/// <summary>
/// Exceptions as M08 approval subjects (no task tables here: the engine owns tasks, SLAs, delegation and decisions). The requester is the
/// conflicted user (BR-09); the engine re-checks the manager-alone rule through M01 at decision time. Effects run in the engine's transaction.
/// </summary>
internal sealed class ExceptionSubject(ExcDbContext db, IDocumentCatalogue docs, IClock clock, IAuditWriter audit, IOutbox outbox, ExceptionEffects effects)
    : IApprovalSubject
{
    public string Kind => SubjectKinds.Exception;

    public async Task<SubjectFacts?> GetFactsAsync(Guid subjectId, CancellationToken ct)
    {
        var e = await db.Exceptions.FirstOrDefaultAsync(x => x.Id == subjectId, ct);
        if (e is null) return null;
        var d = await docs.GetAsync(e.DocumentId, ct);
        return new SubjectFacts(Kind, e.Id, e.Code, e.Title("en"), e.Title("ar"), await HashAsync(e, ct), e.RequesterId, [e.RequesterId], e.DocumentTypeCode,
            null, d?.Classification, d?.DepartmentCode, e.DocumentOwnerId, null, e.Score,
            new Dictionary<string, string> { ["risk_rating"] = e.Level, ["risk_score"] = e.Score.ToString(), ["document_code"] = e.DocumentCode })
        {
            NotificationObjectType = "exception", NotificationObjectId = e.Code,
        };
    }

    public async Task<string?> CurrentHashAsync(Guid subjectId, CancellationToken ct) =>
        await db.Exceptions.FirstOrDefaultAsync(x => x.Id == subjectId, ct) is { } e ? await HashAsync(e, ct) : null;

    /// <summary>What the approvers decide on: clauses, risk, period, justification and controls.</summary>
    private async Task<string> HashAsync(ExceptionRecord e, CancellationToken ct)
    {
        var keys = await db.Clauses.AsNoTracking().Where(c => c.ExceptionId == e.Id).OrderBy(c => c.Ord).Select(c => c.StableKey).ToListAsync(ct);
        var text = string.Join('\u001f', [e.DocumentId.ToString(), string.Join(',', keys), e.Justification, e.Likelihood.ToString(), e.Impact.ToString(),
            e.StartDate.ToString("O"), e.ExpiryDate.ToString("O"), string.Join(';', e.CompensatingControls), e.ScopeText ?? ""]);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    public async Task OnApprovedAsync(Guid subjectId, Guid instanceId, string expectedHash, CancellationToken ct)
    {
        var e = await db.Exceptions.FirstAsync(x => x.Id == subjectId, ct);
        if (await HashAsync(e, ct) != expectedHash) throw new Epms.Kernel.Api.EpmsProblemException(409, "subject_changed");
        if (e.Status != ExceptionStatuses.Pending) return;
        var now = clock.UtcNow;
        e.MoveTo(ExceptionStatuses.Approved, now);
        Timeline.Add(db, e, EventTypes.Approved, null, now);
        await db.SaveChangesAsync(ct);
        audit.Record("exception.approved", "exception", e.Code, new { status = ExceptionStatuses.Pending }, new { status = e.Status, instanceId });
        outbox.Publish(new ExceptionApproved(e.Id, e.Code, e.DocumentId, e.StartDate, e.ExpiryDate, e.Level));
        await effects.NotifyDecidedAsync(e, "approved", ct);
        // EXC-05: an approved renewal replaces the original.
        if (e.RenewalOf is { } originalId && await db.Exceptions.FirstOrDefaultAsync(x => x.Id == originalId, ct) is { } original
            && ExceptionStateMachine.CanMove(original.Status, ExceptionStatuses.Closed))
        {
            await effects.CloseAsync(original, CloseReasons.Renewed, e.Code, null, ct);
            Timeline.Add(db, original, EventTypes.Renewed, null, now, new { renewal = e.Code });
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>Rejected (or returned) → Rejected. A cancelled instance was ended by this module (close, BR-22) or by an admin: an admin cancel
    /// leaves the request withdrawn.</summary>
    public async Task OnEndedAsync(Guid subjectId, Guid instanceId, string outcome, CancellationToken ct)
    {
        var e = await db.Exceptions.FirstOrDefaultAsync(x => x.Id == subjectId, ct);
        if (e is null || e.Status != ExceptionStatuses.Pending || e.WorkflowInstanceId != instanceId) return;
        var now = clock.UtcNow;
        if (outcome == "cancelled")
        {
            await effects.CloseAsync(e, CloseReasons.Withdrawn, null, null, ct);
            return;
        }
        e.MoveTo(ExceptionStatuses.Rejected, now);
        Timeline.Add(db, e, EventTypes.Rejected, null, now, new { outcome });
        await db.SaveChangesAsync(ct);
        audit.Record("exception.rejected", "exception", e.Code, new { status = ExceptionStatuses.Pending }, new { status = e.Status, outcome });
        outbox.Publish(new ExceptionRejected(e.Id, e.Code, e.DocumentId));
        await effects.NotifyDecidedAsync(e, "rejected", ct);
    }
}

/// <summary>Approvals › Exceptions tab (M08 extension point): my open exception tasks with a Decide button to the detail page.</summary>
internal sealed class ExceptionInboxSource(ExcDbContext db, ExcAccess access, IApprovalReader reader, IFeatureFlags flags) : IApprovalInboxSource
{
    public string TabKey => "exceptions";

    public async Task<IReadOnlyList<InboxRow>?> RowsForCurrentUserAsync(CancellationToken ct)
    {
        if (!await flags.IsEnabledAsync(KernelFlags.Exceptions, ct)) return null;
        var tasks = await reader.PendingForUserAsync(access.Me, ct);
        if (!access.CanApprove && tasks.Count == 0) return null;
        var byInstance = tasks.GroupBy(t => t.InstanceId).ToDictionary(g => g.Key, g => g.First());
        var ids = byInstance.Keys.ToList();
        var rows = await db.Exceptions.AsNoTracking().Where(e => e.WorkflowInstanceId != null && ids.Contains(e.WorkflowInstanceId.Value)
            && e.Status == ExceptionStatuses.Pending).ToListAsync(ct);
        var exIds = rows.Select(r => r.Id).ToList();
        var clauses = await db.Clauses.AsNoTracking().Where(c => exIds.Contains(c.ExceptionId)).OrderBy(c => c.Ord).ToListAsync(ct);
        return rows.Select(e =>
        {
            var t = byInstance[e.WorkflowInstanceId!.Value];
            var numbers = string.Join(", ", clauses.Where(c => c.ExceptionId == e.Id).Select(c => "§" + c.ClauseNumber));
            return new InboxRow(t.TaskId.ToString(), e.Code, e.Title("en"), e.Title("ar"), $"{e.DocumentCode} {numbers}|{e.StartDate:yyyy-MM-dd}|{e.ExpiryDate:yyyy-MM-dd}",
                e.RequesterId, $"{e.Level}:{e.Score}", t.DueAt, $"/exceptions/{e.Code}");
        }).OrderBy(r => r.DueAt ?? DateTimeOffset.MaxValue).ToList();
    }
}

/// <summary>My Tasks "Exceptions" items (M12): exception approvals assigned to the user.</summary>
internal sealed class ExceptionTaskSource(ExcDbContext db, IApprovalReader reader, IFeatureFlags flags) : ITaskSource
{
    public string Type => TaskTypes.Exception;

    public async Task<IReadOnlyList<TaskItem>> GetTasksAsync(TaskRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!await flags.IsEnabledAsync(KernelFlags.Exceptions, ct)) return [];
        var tasks = await reader.PendingForUserAsync(request.UserId, ct);
        if (tasks.Count == 0) return [];
        var byInstance = tasks.GroupBy(t => t.InstanceId).ToDictionary(g => g.Key, g => g.First());
        var ids = byInstance.Keys.ToList();
        var rows = await db.Exceptions.AsNoTracking().Where(e => e.WorkflowInstanceId != null && ids.Contains(e.WorkflowInstanceId.Value)
            && e.Status == ExceptionStatuses.Pending).ToListAsync(ct);
        return rows.Select(e =>
        {
            var t = byInstance[e.WorkflowInstanceId!.Value];
            var status = t.DueAt is { } due && due < request.Now ? TaskStatuses.Overdue
                : t.DueAt is { } d2 && d2 <= request.Now.AddDays(ExceptionPeriod.TaskDueSoonDays) ? TaskStatuses.DueSoon : TaskStatuses.Open;
            return new TaskItem($"exc:{t.TaskId}", TaskTypes.Exception, e.Id, e.Code, e.Title("en"), e.TitleAr, $"{e.DocumentCode} · {t.StepNameEn}",
                $"{e.DocumentCode} · {t.StepNameAr}", t.DueAt, status, "file-warning", status == TaskStatuses.Overdue ? "t-red" : "t-amber",
                $"/exceptions/{e.Code}", "decide");
        }).ToList();
    }
}
