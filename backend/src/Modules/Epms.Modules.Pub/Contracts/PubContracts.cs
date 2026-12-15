using Epms.Kernel.Events;

namespace Epms.Modules.Pub.Contracts;

public static class PubPermissions
{
    /// <summary>Publish, schedule, withdraw and retire (SRS §10 "Publish, withdraw, retire").</summary>
    public const string PublishRetire = "pub.publish_retire";
    public const string ManageCampaigns = "att.manage_campaigns";
    public const string AuditView = "audit.view";
}

public static class PublicationStatuses
{
    public const string Scheduled = "scheduled", Published = "published", Superseded = "superseded", Retired = "retired", Withdrawn = "withdrawn",
        Cancelled = "cancelled";
}

public static class AudienceAttributes
{
    public const string All = "all", OrgUnit = "org_unit", Role = "role", JobTitle = "job_title", Location = "location", Group = "group",
        EmploymentType = "employment_type", User = "user";
    public static readonly string[] Every = [All, OrgUnit, Role, JobTitle, Location, Group, EmploymentType, User];
    /// <summary>BR-11: a Restricted document may only include named people or groups.</summary>
    public static readonly string[] RestrictedIncludes = [Group, User];
}

public static class AttestationFrequencies
{
    public const string Once = "once", EachMajor = "each_major", EveryNMonths = "every_n_months";
    public static readonly string[] All = [Once, EachMajor, EveryNMonths];
}

/// <summary>One include or exclude line of an audience. Values are unit codes, role ids, job titles (English), location ids, group ids, employment types or user ids.</summary>
public sealed record AudienceLine(string Mode, string Attr, IReadOnlyList<string> Values, bool IncludeDescendants = true);

public sealed record ReadProof(bool ScrollToEnd, int? MinReadingSeconds, bool OpenAttachments);

/// <summary>Attestation settings chosen at publish (SRS §6.2 "Publication"). M10 reads them through <see cref="IPublicationReader"/>.</summary>
public sealed record AttestationSettings(bool Required, int DueDays, string Frequency, int? FrequencyMonths, ReadProof ReadProof, bool QuizRequired,
    Guid? CampaignId);

public sealed record PublicationInfo(Guid Id, Guid DocumentId, Guid VersionId, string VersionLabel, IReadOnlyList<string> Languages, string Status,
    DateTimeOffset EffectiveAt, DateTimeOffset? PublishedAt, Guid? PublishedBy, Guid AudienceRuleId, IReadOnlyList<AudienceLine> Audience, bool Dynamic,
    int AudienceCount, bool Silent, AttestationSettings Attestation, bool MasterOnlyBanner, bool ExternalVisible, bool Public, bool Materialising,
    bool RetirementPending);

/// <summary>The version's knowledge check as the publish wizard shows it (M11 fills it; M09 registers a fallback with none).</summary>
public sealed record KnowledgeCheckInfo(bool Ready, int Questions, int PassMark, int? Attempts);

/// <summary>Port implemented by M11: publishing with "quiz required" is refused until the quiz is ready (B4).</summary>
public interface IKnowledgeCheck
{
    Task<KnowledgeCheckInfo?> GetAsync(Guid versionId, CancellationToken ct);
}

/// <summary>Publications, audience rule and attestation settings (docs/14; M10, M11, M12, M13, M17, M21).</summary>
public interface IPublicationReader
{
    Task<PublicationInfo?> GetAsync(Guid publicationId, CancellationToken ct);
    /// <summary>Only the attestation settings of a publication: one indexed read, for hot paths such as the reading heartbeat (no audience count).</summary>
    Task<AttestationSettings?> AttestationSettingsAsync(Guid publicationId, CancellationToken ct);
    /// <summary>The publication in force for a document (and language, when given): status published.</summary>
    Task<PublicationInfo?> CurrentAsync(Guid documentId, string? language, CancellationToken ct);
    /// <summary>Active audience members of a publication.</summary>
    Task<IReadOnlyList<Guid>> MembersAsync(Guid publicationId, CancellationToken ct);
    /// <summary>
    /// False while a retirement is pending or committed: no new attestation may be assigned (PUB-05: "immediately hide the document
    /// from new attestation assignment").
    /// </summary>
    Task<bool> AcceptsNewAssignmentsAsync(Guid documentId, CancellationToken ct);
}

public sealed record AudiencePreview(int Total, IReadOnlyList<AudienceDelta> PerRule, IReadOnlyList<AudienceUnitCount> ByOrgUnit);
public sealed record AudienceDelta(int Index, int Delta);
public sealed record AudienceUnitCount(string? UnitCode, string NameEn, string NameAr, int Count);

/// <summary>Evaluate an audience rule to users and counts (docs/14; M10 assignment, M12 "applicable to me", M17).</summary>
public interface IAudienceResolver
{
    Task<IReadOnlyList<Guid>> ResolveAsync(Guid ruleId, CancellationToken ct);
    Task<bool> ContainsAsync(Guid ruleId, Guid userId, CancellationToken ct);
    /// <summary>Total, per-line delta and breakdown by org unit. 422 restricted_requires_explicit for a Restricted document with other includes.</summary>
    Task<AudiencePreview> CountAsync(IReadOnlyList<AudienceLine> lines, string classification, CancellationToken ct);
    /// <summary>Members of ad-hoc lines (M10 campaigns keep their own lines). Same checks as <see cref="CountAsync"/>.</summary>
    Task<IReadOnlyList<Guid>> MembersAsync(IReadOnlyList<AudienceLine> lines, string classification, CancellationToken ct);
    Task<bool> ContainsAsync(IReadOnlyList<AudienceLine> lines, Guid userId, CancellationToken ct);
}

public sealed record RetireResult(Guid RetirementId, DateTimeOffset UndoUntil, int AffectedPeople);

/// <summary>Publish, schedule, withdraw, retire and undo retire (docs/14; M13 review outcome "Retire", M14).</summary>
public interface IPublishing
{
    /// <summary>
    /// Starts a retirement that commits after the 10-minute undo window (PUB-05). Checks pub.publish_retire. A document assigned to more than 500
    /// people is refused here with mass_confirmation_required: the typed count is a person's act in the retire dialog (SDC-20).
    /// </summary>
    Task<RetireResult> RetireAsync(Guid documentId, string reason, DateOnly effectiveOn, CancellationToken ct);
    Task UndoRetireAsync(Guid retirementId, CancellationToken ct);
    /// <summary>
    /// M13 review outcome "Retire": the same retirement (undo window, BR-24 typed count) without the pub.publish_retire check, because the
    /// review module checked that the caller owns the document or holds review.record_any.
    /// </summary>
    Task<RetireResult> RetireForReviewAsync(Guid documentId, string reason, DateOnly effectiveOn, int? massConfirm, CancellationToken ct);
    Task UndoRetireForReviewAsync(Guid retirementId, CancellationToken ct);
}

// ── Integration events (docs/14; payload of Pub.VersionPublished is frozen for M10, M15, M20) ────────────────────────────

[IntegrationEvent("Pub.VersionPublished")]
public sealed record VersionPublished(Guid PublicationId, Guid DocumentId, Guid VersionId, IReadOnlyList<string> Languages, string ChangeClass, bool Silent,
    bool AttestationRequired) : IntegrationEvent
{
    /// <summary>Who published (null for a system go-live without a requester); for activity feeds (FS-M17-5).</summary>
    public Guid? ActorId { get; init; }
}
[IntegrationEvent("Pub.VersionSuperseded")]
public sealed record VersionSuperseded(Guid PublicationId, Guid DocumentId, Guid VersionId, Guid SupersededByPublicationId) : IntegrationEvent;
[IntegrationEvent("Pub.PublicationScheduled")]
public sealed record PublicationScheduled(Guid PublicationId, Guid DocumentId, Guid VersionId, DateTimeOffset EffectiveAt) : IntegrationEvent;
[IntegrationEvent("Pub.DocumentWithdrawn")]
public sealed record DocumentWithdrawn(Guid DocumentId, Guid VersionId, Guid? PublicationId, string ToStatus, string Reason) : IntegrationEvent;
[IntegrationEvent("Pub.DocumentRetired")]
public sealed record DocumentRetired(Guid DocumentId, Guid? PublicationId, Guid RetirementId, DateOnly EffectiveOn, string Reason) : IntegrationEvent;
[IntegrationEvent("Pub.RetireUndone")]
public sealed record RetireUndone(Guid DocumentId, Guid RetirementId) : IntegrationEvent;
[IntegrationEvent("Pub.AudienceMembershipChanged")]
public sealed record AudienceMembershipChanged(Guid PublicationId, IReadOnlyList<Guid> Added, IReadOnlyList<Guid> Removed, string Reason) : IntegrationEvent;
