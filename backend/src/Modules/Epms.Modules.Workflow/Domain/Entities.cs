using Epms.Kernel.Data;

namespace Epms.Modules.Workflow.Domain;

public static class TemplateStatuses
{
    public const string Draft = "draft", Active = "active", Retired = "retired";
}

public static class RestartFrom
{
    public const string First = "first", ReturningStep = "returning_step";
}

public static class StepStatuses
{
    public const string Pending = "pending", Active = "active", Completed = "completed", Rejected = "rejected", Returned = "returned",
        Skipped = "skipped", Cancelled = "cancelled", Paused = "paused";
}

public static class TaskStatuses
{
    public const string Open = "open", Decided = "decided", Reassigned = "reassigned", Cancelled = "cancelled", Skipped = "skipped";
}

/// <summary>A workflow template. The editable draft lives here; published versions are immutable rows of <see cref="TemplateVersion"/>.</summary>
public sealed class WfTemplate : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Key { get; set; } = "";
    public string NameEn { get; set; } = "";
    public string NameAr { get; set; } = "";
    public string SubjectKind { get; set; } = "document_version";
    public string Status { get; set; } = TemplateStatuses.Draft;
    public int CurrentVersion { get; set; }
    public int Priority { get; set; } = 100;
    public string DraftGraph { get; set; } = "{\"nodes\":[]}";
    public string DraftSelector { get; set; } = "{}";
    public string DraftRestartFrom { get; set; } = RestartFrom.First;
    public bool DraftFastTrack { get; set; }
    public string? DraftFastTrackExec { get; set; }
    /// <summary>The draft differs from the current version.</summary>
    public bool DraftDirty { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
}

public sealed class TemplateVersion : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid TemplateId { get; set; }
    public int Version { get; set; }
    public string NameEn { get; set; } = "";
    public string NameAr { get; set; } = "";
    public string Graph { get; set; } = "{\"nodes\":[]}";
    public string Selector { get; set; } = "{}";
    public string RestartFrom { get; set; } = Domain.RestartFrom.First;
    public bool FastTrack { get; set; }
    /// <summary>Step node JSON appended on fast-track submissions (null: the executive office head).</summary>
    public string? FastTrackExec { get; set; }
    public DateTimeOffset PublishedAt { get; set; }
    public Guid? PublishedBy { get; set; }
}

public sealed class Instance : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid TemplateVersionId { get; set; }
    public string SubjectKind { get; set; } = "";
    public Guid SubjectId { get; set; }
    public string SubjectHash { get; set; } = "";
    public string Status { get; set; } = "running";
    public bool FastTrack { get; set; }
    public string? FastTrackJustification { get; set; }
    public DateOnly? PlannedEffectiveDate { get; set; }
    public Guid StartedBy { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public string? EndReason { get; set; }
    /// <summary>Author ∪ editors at submit (SoD), frozen for the instance.</summary>
    public Guid[] ConflictedUsers { get; set; } = [];
    public string? RestartedFromNode { get; set; }
    public Guid? PreviousInstanceId { get; set; }
}

public sealed class StepRun : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid InstanceId { get; set; }
    public int Seq { get; set; }
    public string NodeId { get; set; } = "";
    public string Kind { get; set; } = NodeKinds.Step;
    public string NameEn { get; set; } = "";
    public string NameAr { get; set; } = "";
    public string Rule { get; set; } = Rules.Any;
    public int? QuorumN { get; set; }
    /// <summary>The planned units (step node JSON array) for this stage.</summary>
    public string Units { get; set; } = "[]";
    public string Status { get; set; } = StepStatuses.Pending;
    public bool? Outcome { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? PausedAt { get; set; }
}

public sealed class WfTask : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public long Number { get; set; }
    public Guid InstanceId { get; set; }
    public Guid StepRunId { get; set; }
    /// <summary>The step node (a branch inside a parallel block) this task belongs to.</summary>
    public string UnitNodeId { get; set; } = "";
    public Guid AssigneeId { get; set; }
    public string AssigneeSource { get; set; } = "";
    public Guid? DelegatedFrom { get; set; }
    public string Status { get; set; } = TaskStatuses.Open;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public string? Decision { get; set; }
    public string? Comment { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public Guid? DecidedBy { get; set; }
    /// <summary>Role labels the decider held (display only, WF-06).</summary>
    public string? DecidedRole { get; set; }
    public string? VersionHash { get; set; }
    public bool SodDisabled { get; set; }
    public int RemindersSent { get; set; }
    public int EscalationLevel { get; set; }
    public string? EndReason { get; set; }

    public string Code => $"WT-{Number}";
}

public sealed class WfComment : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid InstanceId { get; set; }
    public string? ClauseKey { get; set; }
    public Guid AuthorId { get; set; }
    public string Body { get; set; } = "";
    public Guid[] Mentions { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Delegation : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid FromUser { get; set; }
    public Guid ToUser { get; set; }
    public DateOnly StartsOn { get; set; }
    public DateOnly EndsOn { get; set; }
    public Guid[]? TemplateIds { get; set; }
    public string? Note { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class AdminAction : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid InstanceId { get; set; }
    public Guid? TaskId { get; set; }
    public string Action { get; set; } = "";
    public string Reason { get; set; } = "";
    public Guid? ActorId { get; set; }
    public DateTimeOffset At { get; set; }
}

/// <summary>An SLA milestone already handled for a task (reminders and escalations run once per key, SDC-07).</summary>
public sealed class SlaMark : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid TaskId { get; set; }
    public string Milestone { get; set; } = "";
    public DateTimeOffset At { get; set; }
}
