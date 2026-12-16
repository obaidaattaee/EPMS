using Epms.Kernel.Data;

namespace Epms.Modules.Int.Domain;

// ── Entities (schema int) ───────────────────────────────────────────────────────────────────────────────────────────

public sealed class Connector : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Kind { get; set; } = "";
    public string Status { get; set; } = ConnectorStatus.NotConnected;
    public string Config { get; set; } = "{}";
    public byte[]? SecretEnc { get; set; }
    public string[] SecretsSet { get; set; } = [];
    public DateTimeOffset? LastOkAt { get; set; }
    public string? LastError { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public long Version { get; set; } = 1;
}

public sealed class ProxySetting : ITenantOwned
{
    public Guid TenantId { get; set; }
    public string? ProxyUrl { get; set; }
    public string[] AllowList { get; set; } = [];
    public string[] NoProxy { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
}

public sealed class ApiClient : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Name { get; set; } = "";
    public string ClientId { get; set; } = "";
    public byte[] SecretHash { get; set; } = [];
    public string SecretLast4 { get; set; } = "";
    public int SecretGeneration { get; set; } = 1;
    public string[] Scopes { get; set; } = [];
    public string[] RedirectUris { get; set; } = [];
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RotatedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
}

public sealed class ApiClientUsage : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid ClientId { get; set; }
    public DateOnly Day { get; set; }
    public long Calls { get; set; }
}

public sealed class WebhookSubscription : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Url { get; set; } = "";
    public string[] Events { get; set; } = [];
    public byte[] SecretEnc { get; set; } = [];
    public bool Active { get; set; } = true;
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
}

public sealed class WebhookDelivery : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid SubscriptionId { get; set; }
    public Guid EventId { get; set; }
    public string EventType { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; }
    public string Payload { get; set; } = "{}";
    public byte[] PayloadHash { get; set; } = [];
    public int Attempt { get; set; }
    public string Status { get; set; } = DeliveryStatus.Pending;
    public int? HttpStatus { get; set; }
    public int? LatencyMs { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public DateTimeOffset WindowStartedAt { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class WebhookAttempt : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid DeliveryId { get; set; }
    public int Attempt { get; set; }
    public DateTimeOffset At { get; set; }
    public int? HttpStatus { get; set; }
    public int? LatencyMs { get; set; }
    public string? Error { get; set; }
}

public sealed class ScimToken : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Name { get; set; } = "";
    public byte[] Hash { get; set; } = [];
    public string Last4 { get; set; } = "";
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    /// <summary>Admin opt-in: POST/PUT may link an existing IdP-managed, non-admin person with the same e-mail.</summary>
    public bool AllowAdoption { get; set; }
}

public sealed class ScimUser : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public string UserName { get; set; } = "";
    public string? ExternalId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public long Version { get; set; } = 1;
}

public sealed class ScimGroup : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string DisplayName { get; set; } = "";
    public string? ExternalId { get; set; }
    public Guid? EpmsGroupId { get; set; }
    public Guid[] Members { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public long Version { get; set; } = 1;
}

public sealed class HrSource : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Kind { get; set; } = HrSourceKinds.SftpCsv;
    public string Vendor { get; set; } = "";
    public string ScheduleCron { get; set; } = "0 6 * * *";
    public string Mapping { get; set; } = "{}";
    public string Config { get; set; } = "{}";
    public byte[]? SecretEnc { get; set; }
    public string[] SecretsSet { get; set; } = [];
    public bool Enabled { get; set; } = true;
    public decimal SafetyThresholdPct { get; set; } = 10;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
}

public sealed class HrSyncRun : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid? SourceId { get; set; }
    public string Trigger { get; set; } = "manual";
    public string SourceLabel { get; set; } = "";
    public Guid? FileId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string Status { get; set; } = HrRunStatus.Running;
    public int Records { get; set; }
    public int Joiners { get; set; }
    public int Movers { get; set; }
    public int Leavers { get; set; }
    public int Warnings { get; set; }
    public int Errors { get; set; }
    public string? ErrorCode { get; set; }
    public Guid? StartedBy { get; set; }
    public Guid? ConfirmedBy { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }
}

public sealed class HrSyncItem : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid RunId { get; set; }
    public int Seq { get; set; }
    public string EmployeeNo { get; set; } = "";
    public string? Name { get; set; }
    public Guid? UserId { get; set; }
    public string Event { get; set; } = JmlEvents.Noop;
    public string Record { get; set; } = "{}";
    public string Diff { get; set; } = "{}";
    public string EffectKey { get; set; } = "";
    public string EffectParams { get; set; } = "{}";
    public string Status { get; set; } = HrItemStatus.Pending;
    public string? ErrorCode { get; set; }
    public Guid? OverrideBy { get; set; }
    public DateTimeOffset? OverrideAt { get; set; }
    public string? OverrideValues { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class HrSnapshot : ITenantOwned
{
    public Guid TenantId { get; set; }
    public string EmployeeNo { get; set; } = "";
    public string Record { get; set; } = "{}";
    public byte[] Hash { get; set; } = [];
    public Guid? UserId { get; set; }
    public bool Active { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class DirectoryConnectorRow : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Kind { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status { get; set; } = ConnectorStatus.NotConnected;
    public string Config { get; set; } = "{}";
    public byte[]? SecretEnc { get; set; }
    public string[] SecretsSet { get; set; } = [];
    public string Mapping { get; set; } = "{}";
    public string Rules { get; set; } = "{}";
    public string Schedule { get; set; } = "{\"mode\":\"manual\"}";
    public bool Federation { get; set; }
    public string? DeltaCursor { get; set; }
    public DateTimeOffset? LastSyncAt { get; set; }
    public string? LastError { get; set; }
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class DirectoryRun : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ConnectorId { get; set; }
    public string Trigger { get; set; } = "manual";
    public bool DryRun { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string Status { get; set; } = HrRunStatus.Running;
    public int Created { get; set; }
    public int Updated { get; set; }
    public int Deactivated { get; set; }
    public int Errors { get; set; }
    public string Details { get; set; } = "{}";
    public Guid? StartedBy { get; set; }
}

public sealed class DirectoryMember : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid ConnectorId { get; set; }
    public string ExternalId { get; set; } = "";
    public Guid? UserId { get; set; }
    public string Email { get; set; } = "";
    public byte[] Hash { get; set; } = [];
    public bool InScope { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>An EPMS group a directory connector created (the only groups whose members it may write).</summary>
public sealed class DirectoryGroupOwner : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid ConnectorId { get; set; }
    public string GroupName { get; set; } = "";
    public Guid EpmsGroupId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ChatLink : ITenantOwned
{
    public Guid TenantId { get; set; }
    public string Platform { get; set; } = "";
    public string ExternalUserId { get; set; } = "";
    public Guid UserId { get; set; }
    public string? ExternalTeamId { get; set; }
    public string ConversationRef { get; set; } = "{}";
    public DateTimeOffset LinkedAt { get; set; }
}

public sealed class ChatMessage : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Platform { get; set; } = "";
    public Guid UserId { get; set; }
    public Guid? NotificationDelivery { get; set; }
    public string ObjectType { get; set; } = "";
    public string ObjectId { get; set; } = "";
    public string? ExternalMessageId { get; set; }
    public string ConversationRef { get; set; } = "{}";
    public string Status { get; set; } = "sent";
    public string? Result { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class ExternalTicket : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string System { get; set; } = "";
    public string? ExternalId { get; set; }
    public string? Url { get; set; }
    public string ObjectType { get; set; } = "";
    public Guid ObjectId { get; set; }
    public string Status { get; set; } = "";
    public string? LastError { get; set; }
    public DateTimeOffset? LastSyncedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class LmsLink : ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public string CourseRef { get; set; } = "";
    public string? LtiDeploymentId { get; set; }
    public string LaunchUrl { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
}

public sealed class LtiKey : ITenantOwned
{
    public Guid TenantId { get; set; }
    public string Kid { get; set; } = "";
    public byte[] PrivateKeyEnc { get; set; } = [];
    public string PublicJwk { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class FeedRun : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Feed { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public int Rows { get; set; }
    public string Status { get; set; } = "running";
    public string Target { get; set; } = "";
    public long? CursorFrom { get; set; }
    public long? CursorTo { get; set; }
    public string? Error { get; set; }
}

public sealed class FeedCursor : ITenantOwned
{
    public Guid TenantId { get; set; }
    public string Feed { get; set; } = "";
    public long Position { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

// ── Value sets ──────────────────────────────────────────────────────────────────────────────────────────────────────

public static class ConnectorStatus
{
    public const string NotConnected = "not_connected", Connected = "connected", Error = "error", Disabled = "disabled";
}

public static class ConnectorKinds
{
    public const string Teams = "teams", Slack = "slack", SharePoint = "sharepoint", GDrive = "gdrive", ServiceNow = "servicenow", Jira = "jira",
        LmsLti = "lms_lti", DocuSign = "docusign", SiemSyslog = "siem_syslog", SiemWebhook = "siem_webhook", BiFeed = "bi_feed", Grc = "grc";

    public static readonly string[] All = [Teams, Slack, SharePoint, GDrive, ServiceNow, Jira, LmsLti, DocuSign, SiemSyslog, SiemWebhook, BiFeed, Grc];

    /// <summary>Connectors that reach a public cloud API: unavailable in an air-gapped deployment (§2.2).</summary>
    public static readonly string[] Cloud = [Teams, Slack, SharePoint, GDrive, DocuSign];

    /// <summary>The plan flag each kind needs (TEN-04); kinds without one are in every plan.</summary>
    public static string? FlagOf(string kind) => kind is SiemSyslog or SiemWebhook ? "siem.streaming" : null;
}

public static class DeliveryStatus
{
    public const string Pending = "pending", Delivered = "delivered", Failed = "failed", Dead = "dead";
}

public static class HrSourceKinds
{
    public const string Api = "api", Scim = "scim", SftpCsv = "sftp_csv";
    public static readonly string[] All = [Api, Scim, SftpCsv];
}

public static class HrRunStatus
{
    public const string Running = "running", Success = "success", Partial = "partial", Failed = "failed", AwaitingConfirmation = "awaiting_confirmation";
}

public static class HrItemStatus
{
    public const string Pending = "pending", Success = "success", Failed = "failed", Overridden = "overridden", Skipped = "skipped";
}

public static class JmlEvents
{
    public const string Join = "join", Move = "move", Leave = "leave", Update = "update", Noop = "noop";
}

public static class DirectoryKinds
{
    public const string Ldap = "ldap", Entra = "entra", Okta = "okta", Google = "google";
    public static readonly string[] All = [Ldap, Entra, Okta, Google];
}

public static class ChatPlatforms
{
    public const string Teams = "teams", Slack = "slack";
}
