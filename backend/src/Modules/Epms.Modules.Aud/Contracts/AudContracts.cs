using Epms.Kernel.Events;
using Epms.Modules.Rpt.Contracts;

namespace Epms.Modules.Aud.Contracts;

/// <summary>M18 permission keys (SDC-23). Code checks these and their scopes, never role names.</summary>
public static class AudPermissions
{
    /// <summary>Audit explorer. Scope <c>all</c> = every tenant event; <c>config_events</c> = configuration, role, user, SSO, integration, operator and security events.</summary>
    public const string View = "audit.view";
    public const string Verify = "audit.verify";
    /// <summary>Export audit search results (CSV / PDF).</summary>
    public const string Export = "audit.export";
    /// <summary>Violation-case events in the explorer (default off; protects reporters, M16).</summary>
    public const string Cases = "audit.cases";
    public const string ReadsLogged = Epms.Kernel.Security.KernelPermissions.ReadsLogged;
    /// <summary>Break-glass: import a previous system's audit trail (aud.legacy_events). No template grants it.</summary>
    public const string Import = "audit.import";
    /// <summary>Evidence packs: <c>all</c> = any scope, <c>own</c> = personal evidence only (PRT-07, open to everyone via self.service).</summary>
    public const string EvidenceExport = "evidence.export";
    public const string ElevatedRequest = "elevated.request";
    public const string ElevatedApprove = "elevated.approve";
}

// ── Audit query (docs/14: IAuditQuery, IAuditExportCursor) ─────────────────────────────────────────────────────────

public sealed record AuditFilter(string? Action = null, string? Actor = null, string? ObjectType = null, string? ObjectId = null, DateTimeOffset? From = null,
    DateTimeOffset? To = null, string? Ip = null, string? Query = null, bool IncludeAuditReads = false, bool OperatorOnly = false, string? Family = null);

public sealed record AuditEventRow(Guid Id, long Seq, DateTimeOffset At, string? ActorId, string ActorType, string Action, string ObjectType, string ObjectId,
    string? ObjectLabel, string? Ip, string Hash);

public sealed record AuditEventDetail(Guid Id, long Seq, DateTimeOffset At, string? ActorId, string ActorType, string Action, string ObjectType, string ObjectId,
    string? ObjectLabel, string? Before, string? After, string? Ip, string? UserAgent, string? TraceId, string? PrevHash, string Hash, bool HashValid);

public sealed record AuditPage(IReadOnlyList<AuditEventRow> Items, string? NextCursor, long ApproxTotal);

/// <summary>Scope-aware audit search (SDC-05): the caller's audit.view scope and the violation-case rule are applied server-side.</summary>
public interface IAuditQuery
{
    Task<AuditPage> SearchAsync(AuditFilter filter, string? cursor, int limit, CancellationToken ct);
}

public sealed record ExportedAuditEvent(long Seq, Guid Id, DateTimeOffset At, string? ActorId, string ActorType, string Action, string ObjectType, string ObjectId,
    string? Before, string? After, string? Ip, string? UserAgent, string? TraceId, string? PrevHash, string Hash);

/// <summary>Reads the whole tenant chain in seq order after a cursor (M20 SIEM streaming). System callers only; not scope-filtered.</summary>
public interface IAuditExportCursor
{
    Task<IReadOnlyList<ExportedAuditEvent>> ReadAfterAsync(long seq, int limit, CancellationToken ct);
}

// ── Evidence packs ──────────────────────────────────────────────────────────────────────────────────────────────────

public static class EvidenceScopeTypes
{
    public const string Documents = "documents", Framework = "framework", Control = "control", Campaign = "campaign", OrgUnit = "org_unit", User = "user";
    public static readonly string[] All = [Documents, Framework, Control, Campaign, OrgUnit, User];
}

public static class EvidenceContents
{
    public const string Versions = "versions", Approvals = "approvals", Attestations = "attestations", Exceptions = "exceptions", Mappings = "mappings",
        AuditExtract = "audit_extract";
    public static readonly string[] All = [Versions, Approvals, Attestations, Exceptions, Mappings, AuditExtract];
}

/// <summary>
/// The resolved scope of a pack: the documents it covers (only those the requester may see), plus the people / campaign / controls that
/// narrow attestation and control sections.
/// </summary>
public sealed record EvidenceScope(string Type, IReadOnlyList<string> Refs, IReadOnlyList<Guid> DocumentIds, IReadOnlyList<Guid> ControlIds, Guid? CampaignId,
    IReadOnlyList<Guid> UserIds, string? OrgUnit, int ExcludedDocuments);

public sealed record EvidencePeriod(DateOnly From, DateOnly To)
{
    public DateTimeOffset Start => new(From.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
    public DateTimeOffset End => new(To.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);
    public bool Contains(DateTimeOffset at) => at >= Start && at <= End;
}

public sealed record EvidenceCsv(string Name, ExportTable Table);
public sealed record EvidenceAttachment(string Path, byte[] Content, string ContentType);

/// <param name="Summary">Short lines printed under the section heading (counts, rates).</param>
public sealed record EvidenceSection(string Key, string Title, IReadOnlyList<string> Summary, IReadOnlyList<ExportTable> Tables, IReadOnlyList<EvidenceCsv> Csv,
    IReadOnlyList<EvidenceAttachment> Attachments);

/// <summary>
/// Extension point (docs/14): one provider per content key. Runs as the requester (their scope and permissions apply). Throwing fails the
/// whole pack (no partial files are ever offered).
/// </summary>
public interface IEvidenceSectionProvider
{
    string Key { get; }
    Task<EvidenceSection> BuildAsync(EvidenceScope scope, EvidencePeriod period, string language, CancellationToken ct);
}

public sealed record EvidencePackRequest(string ScopeType, IReadOnlyList<string> ScopeRefs, DateOnly From, DateOnly To, IReadOnlyList<string> Contents,
    string Language, string? Preset = null);

/// <summary>Queues a pack for the current user (M15 control pack button, M10 campaign evidence, M12 personal evidence). Returns the pack id.</summary>
public interface IEvidencePackService
{
    Task<Guid> RequestAsync(EvidencePackRequest request, CancellationToken ct);
}

// ── Integration events (docs/14) ───────────────────────────────────────────────────────────────────────────────────

[IntegrationEvent("Aud.ChainVerified")]
public sealed record ChainVerified(bool Ok, long HeadSeq) : IntegrationEvent;

[IntegrationEvent("Aud.ChainBroken")]
public sealed record ChainBroken(long FirstBrokenSeq) : IntegrationEvent;

[IntegrationEvent("Aud.Anchored")]
public sealed record Anchored(DateOnly Date, string HeadHash) : IntegrationEvent;

[IntegrationEvent("Aud.EvidencePackReady")]
public sealed record EvidencePackReady(Guid JobId, Guid RequestedBy) : IntegrationEvent;

[IntegrationEvent("Aud.ElevatedAccessRequested")]
public sealed record ElevatedAccessRequested(Guid GrantId, Guid GranteeId, Guid RequestedBy) : IntegrationEvent;

[IntegrationEvent("Aud.ElevatedAccessGranted")]
public sealed record ElevatedAccessGranted(Guid GrantId, Guid GranteeId, DateTimeOffset EndsAt) : IntegrationEvent;
