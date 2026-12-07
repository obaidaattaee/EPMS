# Workflow & approval (M08, schema `wf`)

This module is the approval engine and the screens around it:
- versioned templates and a structured designer;
- routing of a subject through steps, parallel blocks and conditions;
- tasks with SLA reminders and escalation;
- delegations and segregation of duties;
- the approvals inbox and the task page.

SRS: WF-01…12, BR-04, BR-12. Contracts (doc 14): `IApprovalEngine`, `IApprovalSubject`, `IApprovalInboxSource`.

## Model

- **Template**. Selected by a selector: document type, change class, classification, risk and fast track. When several match, priority wins, then specificity.
  - `template` keeps an editable draft (`draft_graph`, `draft_selector`, …).
  - Each publish writes an immutable `template_version` row.
  - Running instances stay on the version they started with.
  - Publishing an unchanged draft is refused with 409 `nothing_to_publish`.
- **Graph** (`WfGraph`). An ordered list of nodes:
  - `step`: one assignee spec, a rule of any/all/quorum, an SLA, an escalation and a fallback;
  - `parallel`: 2 or more single-step branches, with a rule over the branches;
  - `condition`: a field, an operator and a value, with `yes` and `no` lanes.
  - `GraphRules.Validate` returns per-node error codes. The designer shows them on the canvas and the publish endpoint returns them as 422 `graph_invalid`.
- **Instance**. When a subject starts, `Planner.Plan` resolves the conditions against the subject's facts once. The route is fixed at start: stages, then units, then tasks.
  - `step_run` holds a stage. `task` holds one person's work on a unit.
  - Decided tasks are immutable. A database trigger refuses updates to them.
- **Assignees** (`AssigneeResolver`, then `AssigneeFilter`). The resolver produces the people:
  - user, role, head of the document's unit, head of a named unit, or group;
  - delegations replace people within their window and template scope.
  
  The filter then removes:
  - people without `wf.review_approve`;
  - authors and editors while the SoD policy is on.
  
  If nobody is left, the fallback is tried, then holders of `config.documents`, and the step is flagged `unassignable`.
- **Access**. Before an assignee is notified, `IApprovalSubject.OnAssignedAsync` runs. For documents, it adds the assignee to `lib.document.reviewer_ids`, so the "assigned" draft scope (`doc.view_drafts:asg`) lets them open the draft and their notifications carry the real title.

## Using the engine from another module (M14 exceptions, M20/M21 one-tap)

1. Implement `IApprovalSubject` for your kind and register it as a scoped `IApprovalSubject`:

```csharp
internal sealed class ExceptionSubject(ExcDbContext db) : IApprovalSubject
{
    public string Kind => SubjectKinds.Exception;
    public async Task<SubjectFacts?> GetFactsAsync(Guid id, CancellationToken ct) =>
        await db.Exceptions.Where(e => e.Id == id).Select(e => new SubjectFacts(Kind, e.Id, e.Code, e.TitleEn, e.TitleAr, e.Hash, e.RequesterId,
            new[] { e.RequesterId }, "EXC", "major", e.Classification, e.DepartmentCode, e.OwnerId, null, e.RiskScore,
            new Dictionary<string, string>())).FirstOrDefaultAsync(ct);
    public async Task<string?> CurrentHashAsync(Guid id, CancellationToken ct) => (await db.Exceptions.FindAsync([id], ct))?.Hash;
    public Task OnApprovedAsync(Guid id, Guid instanceId, string hash, CancellationToken ct) => /* mark approved */ Task.CompletedTask;
    public Task OnEndedAsync(Guid id, Guid instanceId, string outcome, CancellationToken ct) => /* back to editable */ Task.CompletedTask;
    // Optional: grant access to the people who get tasks before they are notified.
    public Task OnAssignedAsync(Guid id, IReadOnlyCollection<Guid> users, CancellationToken ct) => Task.CompletedTask;
}
```

2. Start, decide and cancel through `IApprovalEngine`:

```csharp
var started = await engine.StartAsync(SubjectKinds.Exception, exceptionId, new StartOptions(), ct);       // 422 no_workflow_configured
var result  = await engine.DecideAsync(taskId, Decisions.Approve, comment: null, ct);                     // 403 sod_violation, 409 subject_changed
await engine.CancelAsync(started.InstanceId, "withdrawn by requester", ct);
```

3. To add a tab to the approvals inbox, implement `IApprovalInboxSource`. Its `TabKey` is the i18n key suffix `wf.tab.<key>`. Return null when the caller may not use the tab. The tab shows only while a source is registered.

The rules in step 2 hold for every subject kind:
- a decision is refused when the subject's hash changed after submit;
- the instance row is locked while a decision is recorded;
- deciding the same task twice gives 409.

## Integration events

`Wf.InstanceStarted`, `Wf.TaskAssigned`, `Wf.TaskDecided`, `Wf.TaskEscalated`, `Wf.InfoRequested`, `Wf.InstanceApproved`, `Wf.InstanceRejected`, `Wf.InstanceReturned`. All are published through the outbox in the same transaction as the change.

The module handles these events from other modules:
- `Iam.UserDeactivated`: open tasks move to the fallback (`end_reason = assignee_left`).
- `Ver.ContentSaved`: an open instance on changed content is flagged.

Notifications use the `workflow.*` events of the M07 catalogue.

## Timing (for M17 analytics)

- **SLA days** are working days in the tenant calendar (`ITenantCalendar`: weekend and holidays).
  - A task is due at the end of its last working day in the tenant time zone (`SlaMath.EndOfDay`).
  - A step is due at its longest unit SLA.
- **Sweep**. `SlaSweepJob` runs hourly at :05 for each tenant. For each open task it sends the milestones that are due, each once (`wf.sla_mark`, unique per task and milestone):
  - a reminder at due − 3 working days (`remind-3`);
  - a reminder on the due day (`remind-0`);
  - escalation level L at due + N×L working days (`esc-L`), where N is the step's "escalate after".
  
  A late run sends only the latest reminder and the highest escalation level.
- **Info requests**. When an approver asks for information, the task pauses. On the author's reply a new task resumes with the remaining SLA, so the time spent waiting on the author is not counted.
- **Turnaround** for the inbox KPI and analytics is `decided_at − created_at` per task, and `completed_at − started_at` per instance.
  - Escalation levels sit on `task.escalation_level`.
  - Delegation is visible as `task.delegated_from`.
- **Dev hook** (Development only): `POST /api/v1/wf/dev/sla?task=WT-n&workingDays=5` moves a task's due date back and runs the sweep.

## Seed

The seed creates:
- 5 templates with version history: Policy — major change, Standard / procedure, Light — minor change, Fast-track — regulatory, and Exception — high risk;
- the Security Architecture group;
- WT-2291: AUP v4.0 at Legal, with comments;
- WT-2288 and WT-2289: overdue, with past SLA marks;
- WT-2295: due today;
- a delegation from Faisal to Turki.

Task numbers start at WT-2300 for new work.
