using Epms.Kernel.Data;

namespace Epms.Modules.Rev.Domain;

public static class CycleStatuses
{
    public const string Open = "open", Completed = "completed", Cancelled = "cancelled";
}

public static class Outcomes
{
    public const string NoChange = "no_change", Minor = "minor", Major = "major", Retire = "retire";
    public static readonly string[] All = [NoChange, Minor, Major, Retire];
}

public static class FrequencySources
{
    public const string TypeDefault = "type_default", Override = "override";
}

public static class TransferReasons
{
    public const string Leaver = "leaver", Mover = "mover", Manual = "manual";
}

public static class TransferStatuses
{
    public const string Pending = "pending", Done = "done", Failed = "failed";
}

public static class HoldScopes
{
    public const string Document = "document", DocumentType = "document_type", OrgUnit = "org_unit", Tenant = "tenant";
    public static readonly string[] All = [Document, DocumentType, OrgUnit, Tenant];
}

public static class RetentionActions
{
    public const string Archive = "archive", Purge = "purge", SkippedHold = "skipped_hold";
}

public static class ReminderKindsLog
{
    public const string Reminder = "reminder", Escalation = "escalation", Manual = "manual";
}

/// <summary>One row per published document (REV-01). <c>next_review_date = anchor_date + frequency_months</c>.</summary>
public sealed class ReviewSchedule : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public int FrequencyMonths { get; set; }
    public string FrequencySource { get; set; } = FrequencySources.TypeDefault;
    public string? OverrideReason { get; set; }
    public DateOnly AnchorDate { get; set; }
    public DateOnly NextReviewDate { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>A review of one due date. Opened by the sweep at the first reminder; one open cycle per document.</summary>
public sealed class ReviewCycle : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public DateOnly DueDate { get; set; }
    public string Status { get; set; } = CycleStatuses.Open;
    public string Stage { get; set; } = ReviewStages.None;
    public int StageRank { get; set; }
    public Guid OwnerIdAtOpen { get; set; }
    public Guid[] EscalatedTo { get; set; } = [];
    public DateTimeOffset OpenedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? Outcome { get; set; }
    /// <summary>Minor/Major/Retire chosen but not finished yet (the draft is unpublished or the retirement is in its undo window).</summary>
    public string? PendingOutcome { get; set; }
    public string? Notes { get; set; }
    public Guid? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public Guid? RevisionVersionId { get; set; }
    public Guid? RetirementId { get; set; }
    public string? StageBeforeRetire { get; set; }
    public long Version { get; set; } = 1;
}

public sealed class ReminderLog : ITenantOwned
{
    public Guid TenantId { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public Guid CycleId { get; set; }
    public string Stage { get; set; } = "";
    public Guid RecipientId { get; set; }
    public string Kind { get; set; } = ReminderKindsLog.Reminder;
    public DateOnly OnDay { get; set; }
    public DateTimeOffset SentAt { get; set; }
}

public sealed class OwnershipTransfer : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public Guid FromUser { get; set; }
    public Guid? ToUser { get; set; }
    public string Reason { get; set; } = TransferReasons.Leaver;
    public DateOnly DueBy { get; set; }
    public string Status { get; set; } = TransferStatuses.Pending;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ExecutedAt { get; set; }
    public DateOnly? LastAlertOn { get; set; }
    public string? Error { get; set; }
}

/// <summary>Per document type: archive period and whether owners may change the review frequency (D-M13-3).</summary>
public sealed class TypeRule : ITenantOwned
{
    public Guid TenantId { get; set; }
    public string TypeCode { get; set; } = "";
    public int ArchiveAfterMonths { get; set; }
    public bool OwnerOverride { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class RetentionPolicySnapshot : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string TypeCode { get; set; } = "";
    public int ArchiveAfterMonths { get; set; }
    public int PurgeAfterMonths { get; set; }
    public DateTimeOffset EffectiveFrom { get; set; }
}

public sealed class LegalHold : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string NameEn { get; set; } = "";
    public string? NameAr { get; set; }
    public string? MatterRef { get; set; }
    public string ScopeType { get; set; } = HoldScopes.Document;
    public string? ScopeRef { get; set; }
    public string Reason { get; set; } = "";
    public Guid PlacedBy { get; set; }
    public DateTimeOffset PlacedAt { get; set; }
    public Guid? ReleasedBy { get; set; }
    public DateTimeOffset? ReleasedAt { get; set; }
    public string? ReleaseReason { get; set; }
    public bool Active => ReleasedAt is null;
}

public sealed class RetentionAction : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid JobRunId { get; set; }
    public Guid VersionId { get; set; }
    public Guid DocumentId { get; set; }
    public string DocumentCode { get; set; } = "";
    public string? VersionLabel { get; set; }
    public string Action { get; set; } = RetentionActions.Archive;
    public Guid[] HoldIds { get; set; } = [];
    public Guid? SnapshotId { get; set; }
    public DateTimeOffset At { get; set; }
}
