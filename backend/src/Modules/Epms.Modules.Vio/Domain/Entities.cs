using Epms.Kernel.Data;

namespace Epms.Modules.Vio.Domain;

public static class CaseStatus
{
    public const string New = "new", Triage = "triage", Investigating = "investigating", ClosedSub = "closed_sub", ClosedUnsub = "closed_unsub";
    public static readonly string[] All = [New, Triage, Investigating, ClosedSub, ClosedUnsub];
    public static readonly string[] Open = [New, Triage, Investigating];
    public static bool IsClosed(string s) => s is ClosedSub or ClosedUnsub;
}

public static class CaseRoles
{
    public const string Lead = "lead", Member = "member";
}

public static class MessageDirection
{
    public const string ReporterToTeam = "reporter_to_team", TeamToReporter = "team_to_reporter";
}

public static class Severity
{
    public static readonly string[] All = ["low", "medium", "high", "critical"];
}

public sealed class Category : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Key { get; set; } = "";
    public string NameEn { get; set; } = "";
    public string NameAr { get; set; } = "";
    public bool Active { get; set; } = true;
    public int Sort { get; set; }
    public string Name(string lang) => lang == "ar" ? NameAr : NameEn;
}

public sealed class VioSettings : ITenantOwned
{
    public Guid TenantId { get; set; }
    public bool AnonymousEnabled { get; set; } = true;
    public bool ExternalEnabled { get; set; } = true;
    public bool ReporterSeesOutcome { get; set; }
    public Guid[] IntakeUserIds { get; set; } = [];
    public string[] ItsmFields { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedBy { get; set; }
}

public sealed class Case : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    /// <summary>CASE-nnnn: the staff reference (URLs, notifications).</summary>
    public string Ref { get; set; } = "";
    public string KeyHint { get; set; } = "";
    /// <summary>The full key for named cases only; null for anonymous ones (only the hash exists).</summary>
    public string? KeyClear { get; set; }
    public bool Anonymous { get; set; }
    public Guid? ReporterId { get; set; }
    public Guid CategoryId { get; set; }
    public Guid? DocumentId { get; set; }
    public string? DocumentCode { get; set; }
    public byte[] Description { get; set; } = [];
    public string Status { get; set; } = CaseStatus.New;
    public string? Severity { get; set; }
    public Guid? InvestigatorId { get; set; }
    public DateTimeOffset OpenedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public byte[]? OutcomeFinding { get; set; }
    public string? ItsmRef { get; set; }
    public DateTimeOffset LastActivityAt { get; set; }
    public long Version { get; set; } = 1;

    /// <summary>What staff see as the key: the full key of a named case, a masked one for an anonymous case.</summary>
    public string DisplayKey => KeyClear ?? $"VC-····-{KeyHint}";
}

public sealed class CaseKey : ITenantOwned
{
    public Guid CaseId { get; set; }
    public Guid TenantId { get; set; }
    public Guid LookupKeyId { get; set; }
    public byte[] Lookup { get; set; } = [];
    public string KeyHash { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public int FailedAttempts { get; set; }
    public DateTimeOffset? LockedUntil { get; set; }
}

public sealed class CaseMember : ITenantOwned
{
    public Guid CaseId { get; set; }
    public Guid UserId { get; set; }
    public Guid TenantId { get; set; }
    public string Role { get; set; } = CaseRoles.Member;
    public Guid? AddedBy { get; set; }
    public DateTimeOffset AddedAt { get; set; }
}

public sealed class Message : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CaseId { get; set; }
    public string Direction { get; set; } = MessageDirection.ReporterToTeam;
    public Guid? AuthorUserId { get; set; }
    public byte[] Body { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
}

public sealed class Note : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CaseId { get; set; }
    public Guid AuthorId { get; set; }
    public byte[] Body { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Evidence : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CaseId { get; set; }
    public Guid FileId { get; set; }
    public string UploadedBySide { get; set; } = "reporter";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class StatusHistory : ITenantOwned
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CaseId { get; set; }
    public string? FromStatus { get; set; }
    public string ToStatus { get; set; } = "";
    public Guid? ByUser { get; set; }
    public DateTimeOffset At { get; set; }
    public byte[]? Reason { get; set; }
}
