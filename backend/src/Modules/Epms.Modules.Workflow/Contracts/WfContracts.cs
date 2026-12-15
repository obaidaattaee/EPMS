using Epms.Kernel.Events;

namespace Epms.Modules.Workflow.Contracts;

/// <summary>Permission keys M08 checks (SRS §10). Never role keys (SDC-23).</summary>
public static class WfPermissions
{
    /// <summary>Design templates, reassign and cancel in-flight work (WF-01, WF-12).</summary>
    public const string ConfigDocuments = "config.documents";
    /// <summary>Be an assignee and decide (scope <c>all</c> also reads every task, read-only).</summary>
    public const string ReviewApprove = "wf.review_approve";
    public const string Submit = "doc.submit";
    public const string AuditView = "audit.view";
    /// <summary>Manage anyone's delegations.</summary>
    public const string ConfigOrg = "config.org";
    /// <summary>Exceptions are decided with exc.approve (M14), documents with wf.review_approve.</summary>
    public const string ExceptionApprove = "exc.approve";

    /// <summary>The permission an assignee needs to receive and decide tasks on this subject kind (SDC-23).</summary>
    public static string ApproveFor(string subjectKind) => subjectKind == SubjectKinds.Exception ? ExceptionApprove : ReviewApprove;
}

public static class SubjectKinds
{
    public const string DocumentVersion = "document_version";
    public const string Exception = "exception";
    public static readonly string[] All = [DocumentVersion, Exception];
}

public static class Decisions
{
    public const string Approve = "approve", Reject = "reject", Return = "return", Info = "info";
    public static readonly string[] All = [Approve, Reject, Return, Info];
    public static bool NeedsComment(string d) => d is Reject or Return;
}

public static class InstanceStatuses
{
    public const string Running = "running", Approved = "approved", Rejected = "rejected", Returned = "returned", Cancelled = "cancelled",
        InfoRequested = "info_requested";
    public static bool IsOpen(string s) => s is Running or InfoRequested;
}

/// <summary>What the engine needs to know about the thing being approved, at submit time (conditions, selector, assignee rules).</summary>
public sealed record SubjectFacts(string Kind, Guid SubjectId, string DisplayId, string TitleEn, string TitleAr, string Hash, Guid StartedBy,
    IReadOnlyList<Guid> ConflictedUserIds, string? DocTypeCode, string? ChangeClass, string? Classification, string? DepartmentCode,
    Guid? OwnerId, string? OwnerUnitCode, decimal? Risk, IReadOnlyDictionary<string, string> Fields)
{
    /// <summary>Notification object (title redaction and the deep link) for this subject.</summary>
    public string NotificationObjectType { get; init; } = "document";
    public string NotificationObjectId { get; init; } = DisplayId;
    /// <summary>Version label shown with the title (e.g. "v4.0"), if the subject has one.</summary>
    public string? Label { get; init; }
    /// <summary>The subject's previous approved state to compare with (documents: the version in force).</summary>
    public Guid? CompareWithId { get; init; }
}

/// <summary>
/// One subject kind's side of the engine (documents here, exceptions in M14): facts, the current hash, and what happens when the instance
/// ends. Effects run inside the engine's transaction.
/// </summary>
public interface IApprovalSubject
{
    string Kind { get; }
    Task<SubjectFacts?> GetFactsAsync(Guid subjectId, CancellationToken ct);
    /// <summary>The subject's content hash now (a mismatch with the instance hash refuses decisions: 409 subject_changed).</summary>
    Task<string?> CurrentHashAsync(Guid subjectId, CancellationToken ct);
    Task OnApprovedAsync(Guid subjectId, Guid instanceId, string expectedHash, CancellationToken ct);
    /// <summary>Rejected, returned or cancelled: the subject goes back to its editable state.</summary>
    Task OnEndedAsync(Guid subjectId, Guid instanceId, string outcome, CancellationToken ct);
    /// <summary>People were given tasks on the subject (before they are notified): e.g. documents grant them draft access.</summary>
    Task OnAssignedAsync(Guid subjectId, IReadOnlyCollection<Guid> userIds, CancellationToken ct) => Task.CompletedTask;
}

/// <param name="IndependentUnit">Appends an independent step (head of this unit) after the template's steps: M14 uses it when the only
/// resolved approver would be the requester's direct manager (BR-09).</param>
public sealed record StartOptions(bool FastTrack = false, string? Justification = null, string? RestartFromNodeId = null, Guid? TemplateId = null,
    string? IndependentUnit = null);

/// <summary>Who each step of a route would go to if the subject were submitted now (conditions evaluated, SoD and delegations applied).</summary>
public sealed record RouteStepPreview(string NodeId, string NameEn, string NameAr, IReadOnlyList<Guid> People, bool Unassignable);
public sealed record StartedInstance(Guid InstanceId, Guid TemplateVersionId, string TemplateName, IReadOnlyList<Guid> FirstAssignees);

/// <summary>The approval engine (docs/14), generic over subject kinds: M04/M08 submission, M14 exceptions, M20/M21 one-tap decisions.</summary>
public interface IApprovalEngine
{
    /// <summary>Selects the template by its selector (or <see cref="StartOptions.TemplateId"/>) and creates the first tasks. 422 no_workflow_configured.</summary>
    Task<StartedInstance> StartAsync(string subjectKind, Guid subjectId, StartOptions options, CancellationToken ct);
    /// <summary>Records the caller's decision on a task. 422 comment_required, 403 sod_violation, 409 subject_changed / already_decided.</summary>
    Task<DecisionResult> DecideAsync(Guid taskId, string decision, string? comment, CancellationToken ct);
    Task CancelAsync(Guid instanceId, string reason, CancellationToken ct);
    /// <summary>The subject's own module ends its open instance (withdrawn, document retired): no permission check, the caller checked.
    /// Does nothing when the instance already ended (redelivered events, SDC-07).</summary>
    Task CancelForSubjectAsync(Guid instanceId, string reason, CancellationToken ct);
    /// <summary>The route a subject would take with this template (or the selected one), without starting anything.</summary>
    Task<IReadOnlyList<RouteStepPreview>> PreviewAsync(string subjectKind, Guid subjectId, Guid? templateId, CancellationToken ct, string? independentUnit = null);
}

public sealed record DecisionResult(Guid TaskId, string Decision, string InstanceStatus, bool SodDisabled);

public sealed record ApprovalTaskInfo(Guid TaskId, string Code, Guid InstanceId, string StepNameEn, string StepNameAr, Guid AssigneeId, Guid? DelegatedFrom,
    string Status, DateTimeOffset? DueAt, string? Decision, DateTimeOffset? DecidedAt);
public sealed record ApprovalInstanceInfo(Guid Id, string SubjectKind, Guid SubjectId, string Status, bool FastTrack, Guid TemplateVersionId,
    DateTimeOffset StartedAt, DateTimeOffset? EndedAt, IReadOnlyList<ApprovalTaskInfo> Tasks);

/// <summary>Instance and task state for other modules (M05 history, M12 My Tasks, M17 reports, M21).</summary>
public interface IApprovalReader
{
    Task<ApprovalInstanceInfo?> LatestForSubjectAsync(string subjectKind, Guid subjectId, CancellationToken ct);
    Task<IReadOnlyList<ApprovalTaskInfo>> PendingForUserAsync(Guid userId, CancellationToken ct);
    /// <summary>Every step of an instance in order (future steps included) with its tasks, for trackers (M14 approval route).</summary>
    Task<IReadOnlyList<RouteStepInfo>> RouteAsync(Guid instanceId, CancellationToken ct);
    /// <summary>Active templates of a subject kind with their step names (M14 routing rules).</summary>
    Task<IReadOnlyList<ApprovalTemplateOption>> TemplatesAsync(string subjectKind, CancellationToken ct);
    /// <summary>Instances for reporting projections (M17): one instance, or every instance when null (catch-up).</summary>
    Task<IReadOnlyList<ApprovalInstanceFact>> InstanceFactsAsync(Guid? instanceId, CancellationToken ct);
    /// <summary>Decided tasks for reporting projections (M17): one instance's, or every decided task when null (catch-up).</summary>
    Task<IReadOnlyList<DecidedTaskFact>> DecidedTaskFactsAsync(Guid? instanceId, CancellationToken ct);
}

public sealed record ApprovalInstanceFact(Guid InstanceId, string SubjectKind, Guid SubjectId, string Status, bool FastTrack, DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt);

/// <param name="SodDisabled">Decided while the tenant's self-approval block was off (decision 4 Dec 2026).</param>
public sealed record DecidedTaskFact(Guid TaskId, Guid InstanceId, string SubjectKind, Guid SubjectId, string StepNameEn, string StepNameAr, Guid AssigneeId,
    DateTimeOffset CreatedAt, DateTimeOffset DecidedAt, DateTimeOffset? DueAt, string Decision, bool SodDisabled, bool FastTrack);

/// <summary>Seed and demo data only (other modules' seeders): records an approval at a past time without notifications or checks.</summary>
public interface IApprovalSeeding
{
    /// <summary>Approves the user's open task on the instance as of <paramref name="at"/>; the next step activates as usual.</summary>
    Task SeedApproveAsync(Guid instanceId, Guid userId, DateTimeOffset at, CancellationToken ct);
}

public sealed record RouteStepInfo(string NodeId, string NameEn, string NameAr, string Status, IReadOnlyList<ApprovalTaskInfo> Tasks);
public sealed record ApprovalTemplateOption(Guid Id, string Key, string NameEn, string NameAr, IReadOnlyList<TemplateStepLabel> Steps);
public sealed record TemplateStepLabel(string NameEn, string NameAr);

public sealed record InboxRow(string Id, string Code, string TitleEn, string TitleAr, string? Subtitle, Guid? RequesterId, string? RiskLabel, DateTimeOffset? DueAt,
    string Link);

/// <summary>Extension point (docs/14): extra approvals-inbox tabs, e.g. M14 "Exceptions". The tab shows only when a source is registered.</summary>
public interface IApprovalInboxSource
{
    string TabKey { get; }
    /// <summary>Null when the caller may not use this tab.</summary>
    Task<IReadOnlyList<InboxRow>?> RowsForCurrentUserAsync(CancellationToken ct);
}

/// <summary>Active delegations on a day (M08 WF-11), for modules that let a delegate act for someone (M12: answering owner questions).</summary>
public interface IDelegationReader
{
    /// <summary>People who delegated to this user and whose delegation covers the day.</summary>
    Task<IReadOnlyList<Guid>> ActingForAsync(Guid delegateId, DateOnly day, CancellationToken ct);
    /// <summary>People this user delegated to for the day.</summary>
    Task<IReadOnlyList<Guid>> DelegatesOfAsync(Guid userId, DateOnly day, CancellationToken ct);
}

// ── Integration events (docs/14) ───────────────────────────────────────────────────────────────────────────────────

[IntegrationEvent("Wf.InstanceStarted")]
public sealed record InstanceStarted(Guid InstanceId, string SubjectKind, Guid SubjectId, Guid TemplateVersionId, bool FastTrack) : IntegrationEvent;
[IntegrationEvent("Wf.TaskAssigned")]
public sealed record TaskAssigned(Guid TaskId, Guid InstanceId, Guid AssigneeId, Guid? DelegatedFrom, DateTimeOffset? DueAt) : IntegrationEvent;
[IntegrationEvent("Wf.TaskDecided")]
public sealed record TaskDecided(Guid TaskId, Guid InstanceId, string Decision, Guid DecidedBy, bool SodDisabled) : IntegrationEvent;
[IntegrationEvent("Wf.TaskEscalated")]
public sealed record TaskEscalated(Guid TaskId, Guid InstanceId, int Level, IReadOnlyList<Guid> NotifiedUserIds) : IntegrationEvent;
[IntegrationEvent("Wf.InfoRequested")]
public sealed record InfoRequested(Guid TaskId, Guid InstanceId) : IntegrationEvent;
[IntegrationEvent("Wf.InstanceApproved")]
public sealed record InstanceApproved(Guid InstanceId, string SubjectKind, Guid SubjectId, bool FastTrack) : IntegrationEvent;
[IntegrationEvent("Wf.InstanceRejected")]
public sealed record InstanceRejected(Guid InstanceId, string SubjectKind, Guid SubjectId) : IntegrationEvent;
[IntegrationEvent("Wf.InstanceReturned")]
public sealed record InstanceReturned(Guid InstanceId, string SubjectKind, Guid SubjectId, string RestartFromNodeId) : IntegrationEvent;
[IntegrationEvent("Wf.InstanceCancelled")]
public sealed record InstanceCancelled(Guid InstanceId, string SubjectKind, Guid SubjectId, string Reason) : IntegrationEvent;
[IntegrationEvent("Wf.TemplateChanged")]
public sealed record TemplateChanged(Guid TemplateId, Guid TemplateVersionId, int Version) : IntegrationEvent;
