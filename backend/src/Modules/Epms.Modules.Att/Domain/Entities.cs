using System.Net;
using Epms.Kernel.Data;

namespace Epms.Modules.Att.Domain;

public sealed class Attestation : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public Guid DocumentId { get; set; }
    public Guid VersionId { get; set; }
    public string VersionLabel { get; set; } = "";
    public Guid? PublicationId { get; set; }
    public Guid? CampaignId { get; set; }
    public string Status { get; set; } = AttStatuses.Assigned;
    public DateTimeOffset AssignedAt { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public string Source { get; set; } = AttSources.Publication;
    public DateTimeOffset? OpenedAt { get; set; }
    public DateTimeOffset? ReadProofMetAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public bool Late { get; set; }
    public string? Language { get; set; }
    public IPAddress? Ip { get; set; }
    public string? UserAgent { get; set; }
    public string? StatementText { get; set; }
    public string? StatementHash { get; set; }
    public int? QuizScore { get; set; }
    public Guid? QuizAttemptId { get; set; }
    public bool Offline { get; set; }
    public Guid? OfflineEvidenceFileId { get; set; }
    public Guid? OfflineRecordedBy { get; set; }
    public string? OfflineNote { get; set; }
    public string? DeclineReason { get; set; }
    public string? CancelReason { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public int EscalationLevel { get; set; }
    public int RemindersSent { get; set; }
    public DateTimeOffset? LastRemindedAt { get; set; }
    public DateOnly? RetainUntil { get; set; }
    public long Version { get; set; } = 1;

    public bool IsOpen => AttStatuses.IsOpen(Status);
}

public sealed class ReadProgress : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid AttestationId { get; set; }
    public int MaxScrollPct { get; set; }
    public int ActiveSeconds { get; set; }
    public List<Guid> AttachmentsOpened { get; set; } = [];
    public DateTimeOffset? LastHeartbeatAt { get; set; }
}

public sealed class Campaign : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string NameEn { get; set; } = "";
    public string? NameAr { get; set; }
    public string Status { get; set; } = CampaignStatuses.Active;
    public string Kind { get; set; } = CampaignKinds.Fixed;
    public Guid? AudienceRuleId { get; set; }
    /// <summary>JSON array of M09 audience lines.</summary>
    public string Audience { get; set; } = "[]";
    public int AudienceCount { get; set; }
    public DateOnly StartsOn { get; set; }
    public DateOnly? DueOn { get; set; }
    public int? RollingDays { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public long Version { get; set; } = 1;

    public string Name(string lang) => lang == "ar" && !string.IsNullOrWhiteSpace(NameAr) ? NameAr! : NameEn;
}

public sealed class CampaignItem : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid CampaignId { get; set; }
    public Guid DocumentId { get; set; }
}

public sealed class ReminderLog : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid AttestationId { get; set; }
    public string Kind { get; set; } = "";
    public int Seq { get; set; }
    public DateTimeOffset SentAt { get; set; }
    public Guid? SentBy { get; set; }
    public Guid? RecipientId { get; set; }
}

public sealed class DisciplinarySetting : ITenantOwned
{
    public Guid TenantId { get; set; }
    public string TypeCode { get; set; } = "";
    public bool Enabled { get; set; }
    public int ThresholdDays { get; set; } = 30;
    public string Channel { get; set; } = DisciplinaryChannels.Notification;
    public string? WebhookUrl { get; set; }
    public string? WebhookSecret { get; set; }
    public long Version { get; set; } = 1;
}

public sealed class DisciplinaryCase : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid AttestationId { get; set; }
    public string Trigger { get; set; } = "";
    public string Channel { get; set; } = "";
    public string Status { get; set; } = "pending";
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
}

public sealed class StatementTemplate : ITenantOwned
{
    public Guid TenantId { get; set; }
    public string TypeCode { get; set; } = "";
    public string TextEn { get; set; } = "";
    public string TextAr { get; set; } = "";
}

public sealed class QuizResult : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public Guid VersionId { get; set; }
    public int Score { get; set; }
    public bool Passed { get; set; }
    public DateTimeOffset TakenAt { get; set; }
}

public static class AttStatuses
{
    public const string Assigned = "assigned", InProgress = "in_progress", Completed = "completed", Declined = "declined", Overdue = "overdue",
        Cancelled = "cancelled";
    public static readonly string[] Open = [Assigned, InProgress, Overdue];
    public static bool IsOpen(string s) => s is Assigned or InProgress or Overdue;
}

public static class AttSources
{
    public const string Publication = "publication", Joiner = "joiner", Periodic = "periodic", Campaign = "campaign", Offline = "offline";
}

public static class CancelReasons
{
    public const string SupersededByMajor = "superseded_by_major", UserLeft = "user_left", DocumentRetired = "document_retired",
        LeftAudience = "left_audience", CampaignCancelled = "campaign_cancelled";
}

public static class CampaignStatuses
{
    public const string Draft = "draft", Active = "active", Completed = "completed", Cancelled = "cancelled";
}

public static class CampaignKinds
{
    public const string Fixed = "fixed", Rolling = "rolling";
}

public static class ReminderKindsAtt
{
    public const string BeforeDue = "before_due", Due = "due", OverdueRepeat = "overdue_repeat", EscManager = "esc_manager", EscHead = "esc_head",
        Manual = "manual", Bulk = "bulk", Campaign = "campaign";
}

public static class DisciplinaryChannels
{
    public const string Notification = "notification", Webhook = "webhook", HrIntegration = "hr_integration";
    public static readonly string[] All = [Notification, Webhook, HrIntegration];
}
